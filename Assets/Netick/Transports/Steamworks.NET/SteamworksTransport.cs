using System;
using System.Collections.Generic;
using Steamworks;
using static Netick.Transports.Steamworks.SteamworksTransportProvider;

namespace Netick.Transports.Steamworks
{
    public sealed class SteamworksTransport : SteamLobbyTransport, INetworkTransport, INetworkDialer
    {
        private sealed class SteamworksConnection
        {
            public HSteamNetConnection Connection;
            public ulong PlayerSteamID;
            public int Id;
            public bool Outgoing;
        }

        private const int MaxMessages = 256;
        private readonly IntPtr[] _messages = new IntPtr[MaxMessages];
        private readonly Dictionary<HSteamNetConnection, SteamworksConnection> _connections = new();
        private readonly Dictionary<int, SteamworksConnection> _connected = new();
        private readonly Queue<SteamNetConnectionStatusChangedCallback_t> _changes = new();
        private readonly int _sendFlags;
        private readonly bool _forceFlush;

        private ITransportHost _host;
        private HSteamListenSocket _listenSocket;
        private HSteamNetPollGroup _pollGroup;
        private Callback<SteamNetConnectionStatusChangedCallback_t> _onConnectionChange;
        private Callback<LobbyChatUpdate_t> _onMemberChange;
        private bool _checkMembers;
        private int _nextId;
        private ulong? _failedDialTarget;

        private int _port;

        public SteamworksTransport(SteamSendType sendType, bool forceFlush, CSteamID lobby = default, ulong sessionId = 0)
            : base(lobby, sessionId)
        {
            _forceFlush = forceFlush;
            _sendFlags = sendType switch
            {
                SteamSendType.Unreliable => Constants.k_nSteamNetworkingSend_Unreliable,
                SteamSendType.Reliable => Constants.k_nSteamNetworkingSend_Reliable,
                SteamSendType.NoNagle => Constants.k_nSteamNetworkingSend_UnreliableNoNagle,
                SteamSendType.NoDelay => Constants.k_nSteamNetworkingSend_UnreliableNoDelay,
                SteamSendType.ReliableNoNagle => Constants.k_nSteamNetworkingSend_ReliableNoNagle,
                _ => throw new ArgumentOutOfRangeException(nameof(sendType))
            };
        }

        public override bool TryGetRemoteIdentity(int connectionId, out ulong identity)
        {
            identity = _connected.TryGetValue(connectionId, out var connection) ? connection.PlayerSteamID : 0;
            return identity != 0;
        }

        public override void ConnectToRoom(bool everyone)
        {
            ulong owner = RoomOwner;
            if (_host == null || owner == 0 || owner == LocalIdentity)
                return;

            foreach (var connection in _connections.Values)
                if (connection.PlayerSteamID == owner)
                    return;

            Connect(owner.ToString(), _port);
        }

        #region lifetime

        public void Start(ITransportHost host, bool isServer, int port)
        {
            if (_host != null)
                throw new InvalidOperationException("This transport is already running.");
            if (LocalIdentity == 0)
                throw new InvalidOperationException("Steam is not initialized.");

            _host = host ?? throw new ArgumentNullException(nameof(host));
            _port = port;
            try
            {
                SteamNetworkingUtils.InitRelayNetworkAccess();
                _pollGroup = SteamNetworkingSockets.CreatePollGroup();
                if (_pollGroup == HSteamNetPollGroup.Invalid)
                    throw new InvalidOperationException("Steam failed to create a poll group.");

                _onConnectionChange = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnConnectionStatusChanged);
                if (InRoom)
                    _onMemberChange = Callback<LobbyChatUpdate_t>.Create(OnLobbyChanged);

                // a lobby client can become the host without restarting its transport
                if (!isServer && !InRoom)
                    return;

                _listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(port, 0, Array.Empty<SteamNetworkingConfigValue_t>());
                if (_listenSocket == HSteamListenSocket.Invalid)
                    throw new InvalidOperationException($"Steam could not listen on virtual port {port}.");
            }
            catch
            {
                Stop();
                throw;
            }
        }

        public void Stop()
        {
            if (_host == null)
                return;

            _onConnectionChange?.Dispose();
            _onConnectionChange = null;
            _onMemberChange?.Dispose();
            _onMemberChange = null;
            _checkMembers = false;
            foreach (var handle in _connections.Keys)
                SteamNetworkingSockets.CloseConnection(handle, 0, "Session ended", false);
            if (_listenSocket != HSteamListenSocket.Invalid)
                SteamNetworkingSockets.CloseListenSocket(_listenSocket);
            if (_pollGroup != HSteamNetPollGroup.Invalid)
                SteamNetworkingSockets.DestroyPollGroup(_pollGroup);

            _listenSocket = HSteamListenSocket.Invalid;
            _pollGroup = HSteamNetPollGroup.Invalid;
            _connections.Clear();
            _connected.Clear();
            _changes.Clear();
            _failedDialTarget = null;
            _host = null;
        }

        #endregion

        #region connections

        public void Connect(string address, int port)
        {
            if (_host == null)
                throw new InvalidOperationException("Start the transport before connecting.");

            if (!ulong.TryParse(address, out ulong id) || !new CSteamID(id).IsValid() || (InRoom && id != RoomOwner))
            {
                _failedDialTarget = 0;
                return;
            }

            SteamNetworkingIdentity identity = default;
            identity.SetSteamID(new CSteamID(id));
            var handle = SteamNetworkingSockets.ConnectP2P(ref identity, port, 0, Array.Empty<SteamNetworkingConfigValue_t>());
            if (handle == HSteamNetConnection.Invalid)
            {
                _failedDialTarget = id;
                return;
            }

            _connections.Add(handle, new SteamworksConnection { Connection = handle, Outgoing = true, PlayerSteamID = id });
        }

        public void Disconnect(int connectionId)
        {
            if (!_connected.Remove(connectionId, out var connection))
                return;

            _connections.Remove(connection.Connection);
            SteamNetworkingSockets.FlushMessagesOnConnection(connection.Connection);
            SteamNetworkingSockets.CloseConnection(connection.Connection, 0, "Disconnected", false);
        }

        private void OnConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t change)
        {
            // steam dispatches every socket's callbacks to every sandbox
            if ((_listenSocket != HSteamListenSocket.Invalid && change.m_info.m_hListenSocket == _listenSocket)
                || _connections.ContainsKey(change.m_hConn))
                _changes.Enqueue(change);
        }

        private void OnLobbyChanged(LobbyChatUpdate_t change)
        {
            if (change.m_ulSteamIDLobby == Lobby.m_SteamID)
                _checkMembers = true;
        }

        private void CheckMembers()
        {
            _checkMembers = false;
            foreach (var connection in new List<SteamworksConnection>(_connections.Values))
            {
                if (_connections.ContainsKey(connection.Connection) && !IsMember(connection.PlayerSteamID))
                    Close(connection, ConnectionFailedReason.Refused);
            }
        }

        private void ProcessChange(SteamNetConnectionStatusChangedCallback_t change)
        {
            var handle = change.m_hConn;
            var state = change.m_info.m_eState;
            if (!_connections.TryGetValue(handle, out var connection))
            {
                if (state != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting ||
                    _listenSocket == HSteamListenSocket.Invalid || change.m_info.m_hListenSocket != _listenSocket)
                    return;

                ulong remote = change.m_info.m_identityRemote.GetSteamID64();
                if ((InRoom && (RoomOwner != LocalIdentity || !IsMember(remote)))
                    || SteamNetworkingSockets.AcceptConnection(handle) != EResult.k_EResultOK)
                {
                    SteamNetworkingSockets.CloseConnection(handle, 0, "Connection refused", false);
                    return;
                }
                _connections.Add(handle, new SteamworksConnection { Connection = handle, PlayerSteamID = remote });
                return;
            }

            switch (state)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    if (connection.Id != 0)
                        return;

                    ulong identity = change.m_info.m_identityRemote.GetSteamID64();
                    if (identity == 0 || (connection.Outgoing && identity != connection.PlayerSteamID)
                        || (InRoom && (!IsMember(identity) || RoomOwner != (connection.Outgoing ? identity : LocalIdentity)))
                        || !SteamNetworkingSockets.SetConnectionPollGroup(handle, _pollGroup))
                    {
                        Close(connection, ConnectionFailedReason.Refused);
                        return;
                    }

                    connection.PlayerSteamID = identity;
                    connection.Id = ++_nextId;
                    _connected.Add(connection.Id, connection);
                    _host.TransportConnected(connection.Id);
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                    Close(connection, ConnectionFailedReason.Refused);
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    Close(connection, ConnectionFailedReason.Timeout);
                    break;
            }
        }

        private void Close(SteamworksConnection connection, ConnectionFailedReason reason)
        {
            _connections.Remove(connection.Connection);
            SteamNetworkingSockets.CloseConnection(connection.Connection, 0, "Connection closed", false);
            if (_connected.Remove(connection.Id))
                _host.TransportDisconnected(connection.Id);
            else if (connection.Outgoing)
                ReportDialFailure(connection.PlayerSteamID, reason);
        }

        private void ReportDialFailure(ulong target, ConnectionFailedReason reason)
        {
            // a retry to the old host can finish after the lobby changes owners
            if (!InRoom || target == 0 || target == RoomOwner)
                _host.TransportConnectFailed(reason);
        }

        #endregion

        #region packets

        public unsafe void Send(int connectionId, ReadOnlySpan<byte> data)
        {
            if (!_connected.TryGetValue(connectionId, out var connection))
                return;

            fixed (byte* ptr = data)
                SteamNetworkingSockets.SendMessageToConnection(connection.Connection, (IntPtr)ptr, (uint)data.Length, _sendFlags, out _);
            if (_forceFlush)
                SteamNetworkingSockets.FlushMessagesOnConnection(connection.Connection);
        }

        public unsafe void Poll()
        {
            if (_failedDialTarget is ulong target)
            {
                _failedDialTarget = null;
                ReportDialFailure(target, ConnectionFailedReason.Refused);
            }

            while (_changes.TryDequeue(out var change))
                ProcessChange(change);
            if (_checkMembers)
                CheckMembers();
            if (_host == null || _connected.Count == 0)
                return;

            int count = SteamNetworkingSockets.ReceiveMessagesOnPollGroup(_pollGroup, _messages, MaxMessages);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var message = (SteamNetworkingMessage_t*)_messages[i];
                    if (_connections.TryGetValue(message->m_conn, out var connection) && connection.Id != 0)
                        _host.ReceivePacket(connection.Id, new ReadOnlySpan<byte>((void*)message->m_pData, message->m_cbSize));
                }
            }
            finally
            {
                for (int i = 0; i < count; i++)
                    SteamNetworkingMessage_t.Release(_messages[i]);
            }
        }

        #endregion
    }
}
