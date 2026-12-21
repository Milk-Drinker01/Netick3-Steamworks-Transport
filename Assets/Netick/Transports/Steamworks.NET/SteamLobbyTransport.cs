using System;
using Steamworks;

namespace Netick.Transports.Steamworks
{
    public abstract class SteamLobbyTransport : ITransportRoom, ITransportIdentity, ITransportAddresses
    {
        private const string SettingsKey = "Netick.Settings";
        protected readonly string SessionPrefix;

        public CSteamID Lobby { get; }
        public bool InRoom => Lobby.IsValid();
        public ulong RoomOwner => InRoom ? SteamMatchmaking.GetLobbyOwner(Lobby).m_SteamID : 0;
        public ulong LocalIdentity => SteamManager.Initialized ? SteamUser.GetSteamID().m_SteamID : 0;

        protected SteamLobbyTransport(CSteamID lobby, ulong sessionId)
        {
            Lobby = lobby;
            SessionPrefix = sessionId.ToString("X16") + "-";
        }

        public abstract bool TryGetRemoteIdentity(int connectionId, out ulong identity);
        public abstract void ConnectToRoom(bool everyone);

        public string RemoteAddress(int connectionId)
        {
            return TryGetRemoteIdentity(connectionId, out ulong identity) ? identity.ToString() : null;
        }

        public bool TryGetSessionSettings(out byte[] settings)
        {
            settings = null;
            if (!InRoom)
                return false;

            string value = SteamMatchmaking.GetLobbyData(Lobby, SettingsKey);
            if (string.IsNullOrEmpty(value) || !value.StartsWith(SessionPrefix, StringComparison.Ordinal))
                return false;

            try
            {
                settings = Convert.FromBase64String(value.Substring(SessionPrefix.Length));
                return settings.Length != 0;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        public void SetSessionSettings(ReadOnlySpan<byte> settings)
        {
            if (!InRoom || RoomOwner != LocalIdentity)
                return;

            string value = SessionPrefix + Convert.ToBase64String(settings);
            if (value.Length >= Constants.k_cubChatMetadataMax || !SteamMatchmaking.SetLobbyData(Lobby, SettingsKey, value))
                throw new InvalidOperationException("Could not publish Netick session settings in the Steam lobby.");
        }

        protected bool IsMember(ulong id)
        {
            int count = SteamMatchmaking.GetNumLobbyMembers(Lobby);
            for (int i = 0; i < count; i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(Lobby, i).m_SteamID == id)
                    return true;
            return false;
        }
    }
}
