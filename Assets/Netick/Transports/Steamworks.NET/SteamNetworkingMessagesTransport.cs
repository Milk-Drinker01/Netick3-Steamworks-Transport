using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using Steamworks;
using UnityEngine;

namespace Netick.Transports.Steamworks
{
    public sealed class SteamNetworkingMessagesTransport : SteamLobbyTransport, INetworkTransport
    {
        private const string MemberKey = "Netick.Peer";
        private const int HeaderBytes = 16;
        private const int SendFlags = Constants.k_nSteamNetworkingSend_UnreliableNoNagle
            | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

        private sealed class Peer
        {
            public int Id;
            public ulong SteamId;
            public ulong Nonce;
            public SteamNetworkingIdentity Address;
            public double LastReceived;
            public double LastSent;
        }

        private readonly Dictionary<int, Peer> _links = new();
        private readonly Dictionary<ulong, Peer> _peers = new();
        private readonly Dictionary<ulong, ulong> _members = new();
        private readonly HashSet<ulong> _lost = new();
        private readonly IntPtr[] _messages = new IntPtr[256];
        private readonly byte[] _packet = new byte[HeaderBytes + 65507];

        private Callback<SteamNetworkingMessagesSessionRequest_t> _request;
        private Callback<SteamNetworkingMessagesSessionFailed_t> _failed;
        private ITransportHost _host;
        private ulong _nonce;
        private int _channel;
        private int _nextId;
        private double _nextScan;
        private bool _published;
        private bool _ready;

        public SteamNetworkingMessagesTransport(CSteamID lobby, ulong sessionId) : base(lobby, sessionId)
        {
            if (!lobby.IsValid())
                throw new ArgumentException("Shared sessions require a Steam lobby.", nameof(lobby));
        }

        public override bool TryGetRemoteIdentity(int connectionId, out ulong identity)
        {
            identity = _links.TryGetValue(connectionId, out var peer) ? peer.SteamId : 0;
            return identity != 0;
        }

        #region lifetime

        public void Start(ITransportHost host, bool isServer, int port)
        {
            if (_host != null || isServer || LocalIdentity == 0 || !IsMember(LocalIdentity))
                throw new InvalidOperationException("Start one peer per Steam lobby member.");

            _host = host ?? throw new ArgumentNullException(nameof(host));
            _channel = port;
            _nonce = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);
            _nextScan = 0;
            SteamNetworkingUtils.InitRelayNetworkAccess();
            _request = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnRequest);
            _failed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnFailure);
        }

        public void Stop()
        {
            if (_host == null)
                return;

            _request?.Dispose();
            _failed?.Dispose();
            if (_published && IsMember(LocalIdentity))
                SteamMatchmaking.SetLobbyMemberData(Lobby, MemberKey, string.Empty);
            foreach (var peer in _peers.Values)
                SteamNetworkingMessages.CloseChannelWithUser(ref peer.Address, _channel);

            _links.Clear();
            _peers.Clear();
            _members.Clear();
            _lost.Clear();
            _published = false;
            _ready = false;
            _host = null;
        }

        public override void ConnectToRoom(bool everyone)
        {
            _ready |= everyone;
        }

        private void OnRequest(SteamNetworkingMessagesSessionRequest_t request)
        {
            ulong id = request.m_identityRemote.GetSteamID64();
            if (_published && IsMember(id) && TryReadMember(id, out _))
                SteamNetworkingMessages.AcceptSessionWithUser(ref request.m_identityRemote);
        }

        private void OnFailure(SteamNetworkingMessagesSessionFailed_t failure)
        {
            ulong id = failure.m_info.m_identityRemote.GetSteamID64();
            if (_peers.ContainsKey(id))
                _lost.Add(id);
        }

        #endregion

        #region membership

        private bool TryReadMember(ulong id, out ulong nonce)
        {
            string value = SteamMatchmaking.GetLobbyMemberData(Lobby, new CSteamID(id), MemberKey);
            nonce = 0;
            return !string.IsNullOrEmpty(value) && value.StartsWith(SessionPrefix, StringComparison.Ordinal)
                && ulong.TryParse(value.AsSpan(SessionPrefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nonce);
        }

        private void RefreshMembers(double now)
        {
            _nextScan = now + 0.5;
            _members.Clear();
            ulong local = LocalIdentity;
            int count = SteamMatchmaking.GetNumLobbyMembers(Lobby);
            for (int i = 0; i < count; i++)
            {
                ulong id = SteamMatchmaking.GetLobbyMemberByIndex(Lobby, i).m_SteamID;
                if (id != local && TryReadMember(id, out ulong nonce))
                    _members[id] = nonce;
            }

            foreach (var peer in _peers.Values)
            {
                if (!_members.TryGetValue(peer.SteamId, out ulong nonce) || nonce != peer.Nonce || now - peer.LastReceived > 12)
                    _lost.Add(peer.SteamId);
                else if (now - peer.LastSent >= 2)
                    Send(peer.Id, ReadOnlySpan<byte>.Empty);
            }

            DropLostPeers();
            foreach (var member in _members)
            {
                if (_peers.ContainsKey(member.Key))
                    continue;

                var peer = new Peer { Id = ++_nextId, SteamId = member.Key, Nonce = member.Value, LastReceived = now };
                peer.Address.SetSteamID(new CSteamID(peer.SteamId));
                _peers.Add(peer.SteamId, peer);
                _links.Add(peer.Id, peer);
                _host.TransportConnected(peer.Id);
            }
        }

        private void DropLostPeers()
        {
            foreach (ulong id in _lost)
            {
                if (!_peers.TryGetValue(id, out var peer))
                    continue;
                Disconnect(peer.Id);
                _host.TransportDisconnected(peer.Id);
            }
            _lost.Clear();
        }

        public void Disconnect(int connectionId)
        {
            if (!_links.Remove(connectionId, out var peer))
                return;

            _peers.Remove(peer.SteamId);
            SteamNetworkingMessages.CloseChannelWithUser(ref peer.Address, _channel);
        }

        #endregion

        #region packets

        public unsafe void Send(int connectionId, ReadOnlySpan<byte> data)
        {
            if (!_links.TryGetValue(connectionId, out var peer))
                return;

            // sender and receiver change on each join, even in the same lobby
            BinaryPrimitives.WriteUInt64LittleEndian(_packet, _nonce);
            BinaryPrimitives.WriteUInt64LittleEndian(_packet.AsSpan(8), peer.Nonce);
            data.CopyTo(_packet.AsSpan(HeaderBytes));
            fixed (byte* ptr = _packet)
            {
                var result = SteamNetworkingMessages.SendMessageToUser(ref peer.Address, (IntPtr)ptr,
                    (uint)(HeaderBytes + data.Length), SendFlags, _channel);
                if (result == EResult.k_EResultOK)
                    peer.LastSent = Time.realtimeSinceStartupAsDouble;
            }
        }

        public unsafe void Poll()
        {
            if (_host == null)
                return;

            if (!_published)
            {
                if (!_ready && RoomOwner != LocalIdentity)
                    return;

                SteamMatchmaking.SetLobbyMemberData(Lobby, MemberKey, SessionPrefix + _nonce.ToString("X16"));
                _published = true;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= _nextScan)
                RefreshMembers(now);
            else if (_lost.Count != 0)
                DropLostPeers();

            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(_channel, _messages, _messages.Length);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var msg = (SteamNetworkingMessage_t*)_messages[i];
                    if (msg->m_cbSize < HeaderBytes || msg->m_cbSize > _packet.Length
                        || !_peers.TryGetValue(msg->m_identityPeer.GetSteamID64(), out var peer))
                        continue;

                    var packet = new ReadOnlySpan<byte>((void*)msg->m_pData, msg->m_cbSize);
                    if (BinaryPrimitives.ReadUInt64LittleEndian(packet) != peer.Nonce
                        || BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(8)) != _nonce)
                        continue;

                    peer.LastReceived = now;
                    if (packet.Length > HeaderBytes)
                        _host.ReceivePacket(peer.Id, packet.Slice(HeaderBytes));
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
