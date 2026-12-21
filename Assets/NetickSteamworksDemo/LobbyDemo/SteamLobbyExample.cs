using System;
using System.Collections.Generic;
using System.Collections;
using Netick;
using Netick.Transports.Steamworks;
using UnityEngine;
using Netick.Unity;
using Steamworks;
using Network = Netick.Unity.Network;

public class SteamLobbyExample : NetworkEventsListener
{
    public const string LobbyNameKey = "LobbyName";
    public const string LobbyLocationKey = "PingLocation";

    public static event Action<CSteamID> OnLobbyEnteredEvent;
    public static event Action OnLobbyLeftEvent;
    public static event Action OnLobbySearchStart;
    public static event Action<List<CSteamID>> OnLobbySearchFinished;
    public static event Action OnGameServerShutdown;
    public static CSteamID CurrentLobby;
    static CSteamID _lobbyOwner;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void OnLoad()
    {
        CurrentLobby = default;
        _lobbyOwner = default;
        OnLobbyEnteredEvent = delegate { };
        OnLobbyLeftEvent = delegate { };
        OnLobbySearchStart = delegate { };
        OnLobbySearchFinished = delegate { };
        OnGameServerShutdown = delegate { };
    }

    public static bool OwnsCurrentLobby => CurrentLobby.IsValid() && SteamMatchmaking.GetLobbyOwner(CurrentLobby) == SteamUser.GetSteamID();

    [SerializeField] bool AutoStartServerWithLobby = true;
    [SerializeField] bool LeaveLobbyWhenHostLeaves = true;

    [Header("Lobby Host Settings")]
    public SteamLobbyMode CreationMode;
    public SteamLobbySession Session { get; private set; }
    [SerializeField] int NumberOfSlots = 16;

    [Header("Lobby Search Settings")]
    [Tooltip("Use a unique lobby filter when sharing Steam App ID 480.")]
    [SerializeField] string GameName = "Netick3-Steamworks-Transport";
    [SerializeField] DistanceFilter LobbySearchDistance = DistanceFilter.WorldWide;
    [SerializeField] int MinimumSlotsAvailable = 1;

    [Header("Netick Settings")]
    [SerializeField] SteamworksTransportProvider Transport;
    [SerializeField] GameObject SandboxPrefab;
    [SerializeField, Range(1, 65535)] int Port = 4050;

    #region steam callbacks

    private readonly List<IDisposable> _callbacks = new();

    private void Start()
    {
        if (!SteamManager.Initialized)
        {
            Debug.LogWarning("Start Steam and reopen the demo to use matchmaking.");
            return;
        }

        SteamNetworkingUtils.InitRelayNetworkAccess();
        _callbacks.Add(Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested));
        _callbacks.Add(Callback<LobbyCreated_t>.Create(OnLobbyCreated));
        _callbacks.Add(Callback<LobbyEnter_t>.Create(OnLobbyEntered));
        _callbacks.Add(Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate));
        _callbacks.Add(Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdate));
        _callbacks.Add(Callback<LobbyMatchList_t>.Create(OnLobbyMatchListReceived));

        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "+connect_lobby", StringComparison.OrdinalIgnoreCase)
                && ulong.TryParse(args[i + 1], out ulong id) && id != 0)
            {
                JoinLobby(new CSteamID(id));
                break;
            }
        }
    }

    private void OnApplicationQuit()
    {
        if (CurrentLobby.IsValid())
            LeaveLobby();
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        foreach (var callback in _callbacks)
            callback.Dispose();
        _callbacks.Clear();
    }

    private void OnLobbyEntered(LobbyEnter_t callback)
    {
        if (callback.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            Debug.LogWarning($"Could not enter Steam lobby ({callback.m_EChatRoomEnterResponse}).");
            return;
        }

        var lobby = new CSteamID(callback.m_ulSteamIDLobby);
        if (CurrentLobby != lobby && (SteamMatchmaking.GetLobbyData(lobby, "GameName") != GameName
            || !SteamLobbySession.TryRead(lobby, out _)))
        {
            SteamMatchmaking.LeaveLobby(lobby);
            Debug.LogWarning("This lobby is running a different game or transport version.");
            return;
        }

        CurrentLobby = lobby;
        _lobbyOwner = SteamMatchmaking.GetLobbyOwner(lobby);
        SyncSession();
        if (CurrentLobby == lobby)
            OnLobbyEnteredEvent?.Invoke(lobby);
    }

    private void OnLobbyDataUpdate(LobbyDataUpdate_t callback)
    {
        if (callback.m_bSuccess != 0 && callback.m_ulSteamIDLobby == CurrentLobby.m_SteamID
            && callback.m_ulSteamIDMember == callback.m_ulSteamIDLobby)
            SyncSession();
    }

    private void SyncSession()
    {
        if (!SteamLobbySession.TryRead(CurrentLobby, out var advertised))
            return;

        bool changed = Session.Id != advertised.Id;
        Session = advertised;
        if (!changed)
            return;

        if (Sandbox != null)
            Sandbox.Shutdown();
        if (Session.Active && !OwnsCurrentLobby && (AutoStartServerWithLobby || Session.Migrates))
            ConnectToGameServer();
    }

    private void OnLobbyChatUpdate(LobbyChatUpdate_t callback)
    {
        if (callback.m_ulSteamIDLobby != CurrentLobby.m_SteamID)
            return;

        const EChatMemberStateChange left = EChatMemberStateChange.k_EChatMemberStateChangeLeft
            | EChatMemberStateChange.k_EChatMemberStateChangeDisconnected
            | EChatMemberStateChange.k_EChatMemberStateChangeKicked
            | EChatMemberStateChange.k_EChatMemberStateChangeBanned;
        if ((callback.m_rgfChatMemberStateChange & (uint)left) == 0)
            return;

        if (callback.m_ulSteamIDUserChanged == SteamUser.GetSteamID().m_SteamID)
        {
            LeaveLobby();
            return;
        }

        if (callback.m_ulSteamIDUserChanged != _lobbyOwner.m_SteamID)
            return;

        _lobbyOwner = SteamMatchmaking.GetLobbyOwner(CurrentLobby);
        if (Session.Migrates)
            return;
        if (LeaveLobbyWhenHostLeaves)
            LeaveLobby();
        else if (OwnsCurrentLobby)
            EndSession();
    }

    #endregion

    #region lobby

    private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t callback)
    {
        if (CurrentLobby == callback.m_steamIDLobby)
            return;
        if (CurrentLobby.IsValid())
            LeaveLobby();
        JoinLobby(callback.m_steamIDLobby);
    }

    LobbyType _lobbyType;
    List<CSteamID> Matches = new List<CSteamID>();
    public void SearchPublicLobbies()
    {
        if (!SteamManager.Initialized)
            return;

        OnLobbySearchStart?.Invoke();

        SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(MinimumSlotsAvailable);
        SteamMatchmaking.AddRequestLobbyListStringFilter("GameName", GameName, ELobbyComparison.k_ELobbyComparisonEqual);

        switch(LobbySearchDistance)
        {
            case DistanceFilter.Close: SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterClose); break;
            case DistanceFilter.Far: SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterFar); break;
            case DistanceFilter.WorldWide: SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide); break;
        }

        SteamMatchmaking.RequestLobbyList();
    }

    void OnLobbyMatchListReceived(LobbyMatchList_t callback)
    {
        Matches.Clear();

        for (int i = 0; i < callback.m_nLobbiesMatching; i++)
        {
            CSteamID cSteamID = SteamMatchmaking.GetLobbyByIndex(i);

            if (!Matches.Contains(cSteamID) && SteamMatchmaking.GetNumLobbyMembers(cSteamID) != 0
                && SteamLobbySession.TryRead(cSteamID, out _))
                Matches.Add(cSteamID);
        }

        OnLobbySearchFinished?.Invoke(Matches);
    }

    public void CreateLobby(LobbyType lobbyType = LobbyType.Public)
    {
        if (!SteamManager.Initialized || CurrentLobby.IsValid() || _creating)
            return;

        _creating = true;
        _lobbyType = lobbyType;
        Session = new SteamLobbySession(CreationMode, (ushort)Port);
        SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePrivate, NumberOfSlots);
    }

    public void CreateLobby(int lobbyType = 0)
    {
        CreateLobby((LobbyType)lobbyType);
    }

    private bool _creating;

    void OnLobbyCreated(LobbyCreated_t callback)
    {
        _creating = false;
        if (callback.m_eResult != EResult.k_EResultOK)
        {
            Debug.LogWarning($"Could not create Steam lobby ({callback.m_eResult}).");
            return;
        }

        CSteamID lobby = (CSteamID)callback.m_ulSteamIDLobby;
        CurrentLobby = lobby;
        _lobbyOwner = SteamUser.GetSteamID();

        if (!Session.Publish(lobby))
        {
            LeaveLobby();
            return;
        }
        SteamMatchmaking.SetLobbyData(lobby, "GameName", GameName);
        SteamMatchmaking.SetLobbyData(lobby, LobbyNameKey, $"{SteamFriends.GetPersonaName()}'s lobby.");
        StartCoroutine(WaitForPingLocation(lobby));
        SteamMatchmaking.SetLobbyJoinable(lobby, true);

        Debug.Log($"lobby {lobby} was created");

        switch (_lobbyType)
        {
            case LobbyType.Public:
                SteamMatchmaking.SetLobbyType(lobby, ELobbyType.k_ELobbyTypePublic);
                break;
            case LobbyType.FriendsOnly:
                SteamMatchmaking.SetLobbyType(lobby, ELobbyType.k_ELobbyTypeFriendsOnly);
                break;
            case LobbyType.Private:
                SteamMatchmaking.SetLobbyType(lobby, ELobbyType.k_ELobbyTypePrivate);
                break;
        }

        if (AutoStartServerWithLobby)
            StartGameServer();
    }

    IEnumerator WaitForPingLocation(CSteamID lobby)
    {
        float age = SteamNetworkingUtils.GetLocalPingLocation(out var pingLocation);

        while (age < 0f)
        {
            yield return new WaitForSeconds(0.5f);
            age = SteamNetworkingUtils.GetLocalPingLocation(out pingLocation);
        }

        if (CurrentLobby != lobby || !OwnsCurrentLobby)
            yield break;

        SteamNetworkingUtils.ConvertPingLocationToString(ref pingLocation, out string locationString, 256);
        SteamMatchmaking.SetLobbyData(CurrentLobby, LobbyLocationKey, locationString);
    }

    public static void JoinLobby(CSteamID id)
    {
        SteamMatchmaking.JoinLobby(id);
    }

    public void LeaveLobby()
    {
        if (!CurrentLobby.IsValid())
            return;

        StopAllCoroutines();
        if (Sandbox != null)
            Sandbox.Shutdown();
        SteamMatchmaking.LeaveLobby(CurrentLobby);
        CurrentLobby = default;
        _lobbyOwner = default;
        Session = default;
        OnLobbyLeftEvent?.Invoke();
    }

    public enum DistanceFilter
    {
        Close,
        Default,
        Far,
        WorldWide
    }

    public enum LobbyType
    {
        Public,
        FriendsOnly,
        Private
    }
    #endregion

    #region netick

    public void StartGameServer()
    {
        if (!OwnsCurrentLobby || Network.IsRunning)
            return;

        var next = Session.Begin();
        if (!Launch(next))
            return;

        if (!next.Publish(CurrentLobby))
        {
            Debug.LogError("Could not advertise the Netick session.");
            Sandbox.Shutdown();
            return;
        }
        Session = next;
        AdvertiseHost();
    }

    public void ConnectToGameServer()
    {
        if (Network.IsRunning || !CurrentLobby.IsValid() || OwnsCurrentLobby || !Session.Active)
            return;

        if (!Launch(Session) && Session.Migrates)
            LeaveLobby();
    }

    private bool Launch(SteamLobbySession session)
    {
        if (Transport == null || NetickConfig.Default == null)
        {
            Debug.LogError("Assign the Steamworks transport and Netick config before starting a session.");
            return false;
        }

        var config = Instantiate(NetickConfig.Default);
        try
        {
            config.HostMigration = session.Mode == SteamLobbyMode.HostMigration;
            // a restarted lobby can reuse the same socket port
            config.GameVersion = $"{Network.GameVersion}/{session.Id:X16}";
            var mode = session.Shared ? NetworkStartMode.Peer
                : OwnsCurrentLobby ? NetworkStartMode.Host : NetworkStartMode.Client;

            var sandbox = Network.Start(new SandboxLaunchData
            {
                Mode = mode,
                Transport = Transport.MakeLobbyTransport(CurrentLobby, session.Id, session.Shared),
                Port = session.Port,
                Config = config,
                SandboxPrefab = SandboxPrefab
            });
            sandbox.Events.Subscribe(this);
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            return false;
        }
        finally
        {
            Destroy(config);
        }
    }

    public void DisconnectFromServer()
    {
        if (OwnsCurrentLobby)
            EndSession();
        else
            DisconnectClient();
    }

    private void DisconnectClient()
    {
        // steam can elect any remaining lobby member
        if (Session.Active && Session.Migrates)
            LeaveLobby();
        else if (Sandbox != null)
            Sandbox.Shutdown();
    }

    private void EndSession()
    {
        var stopped = new SteamLobbySession(Session.Mode, Session.Port);
        if (!stopped.Publish(CurrentLobby))
        {
            Debug.LogWarning("Could not end the session in the Steam lobby.");
            return;
        }
        Session = stopped;
        if (!Session.Shared)
            SteamMatchmaking.SetLobbyGameServer(CurrentLobby, 0, 0, CSteamID.Nil);
        if (Sandbox != null)
            Sandbox.Shutdown();
    }

    private void AdvertiseHost()
    {
        if (!Session.Shared)
            SteamMatchmaking.SetLobbyGameServer(CurrentLobby, 0, Session.Port, SteamUser.GetSteamID());
    }

    public override void OnBecameHost(NetworkSandbox sandbox)
    {
        _lobbyOwner = SteamMatchmaking.GetLobbyOwner(CurrentLobby);
        if (!OwnsCurrentLobby)
            return;

        SteamMatchmaking.SetLobbyData(CurrentLobby, LobbyNameKey, $"{SteamFriends.GetPersonaName()}'s lobby.");
        StartCoroutine(WaitForPingLocation(CurrentLobby));
        AdvertiseHost();
    }

    public override void OnHostMigrationEnded(NetworkSandbox sandbox)
    {
        _lobbyOwner = SteamMatchmaking.GetLobbyOwner(CurrentLobby);
    }

    public override void OnConnectFailed(NetworkSandbox sandbox, ConnectionFailedReason reason)
    {
        if (sandbox.IsMigratingHost || (Session.Shared && (sandbox.IsSessionHost
            || sandbox.ConnectionCount > 0 || reason == ConnectionFailedReason.Timeout)))
            return;
        Debug.LogWarning($"Could not join the Netick session ({reason}).");
        DisconnectClient();
    }

    public override void OnDisconnectedFromServer(NetworkSandbox sandbox, NetworkDisconnectReason reason)
    {
        DisconnectClient();
    }

    public override void OnShutdown(NetworkSandbox sandbox)
    {
        sandbox.Events.Unsubscribe(this);
        OnGameServerShutdown?.Invoke();
    }

    #endregion
}
