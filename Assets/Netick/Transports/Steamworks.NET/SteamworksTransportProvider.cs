using Netick.Unity;
using Steamworks;
using UnityEngine;

namespace Netick.Transports.Steamworks
{
    [CreateAssetMenu(fileName = "SteamworksTransport", menuName = "Netick/Transport/SteamworksTransport", order = 2)]
    public class SteamworksTransportProvider : NetworkTransportProvider
    {
        [SerializeField]
        SteamSendType SteamDataSendType = SteamSendType.NoNagle;

        [SerializeField]
        bool FlushMessages = true;

        public override INetworkTransport MakeTransportInstance() => new SteamworksTransport(SteamDataSendType, FlushMessages);

        public INetworkTransport MakeLobbyTransport(CSteamID lobby, ulong sessionId, bool peerToPeer)
        {
            if (!lobby.IsValid())
                throw new System.ArgumentException("Join a Steam lobby first.", nameof(lobby));
            if (sessionId == 0)
                throw new System.ArgumentOutOfRangeException(nameof(sessionId));

            return peerToPeer
                ? new SteamNetworkingMessagesTransport(lobby, sessionId)
                : new SteamworksTransport(SteamDataSendType, FlushMessages, lobby, sessionId);
        }

        public enum SteamSendType : int
        {
            Unreliable = 0,
            Reliable = 1,
            NoNagle = 2,
            NoDelay = 3,
            ReliableNoNagle = 4
        }
    }
}
