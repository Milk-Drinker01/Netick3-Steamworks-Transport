using Steamworks;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Network = Netick.Unity.Network;

namespace Netick.Examples.Steam
{
    public class SteamLobbyMenu : MonoBehaviour
    {
        public static SteamLobbyMenu instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void OnLoad() => instance = null;

        [SerializeField] private SteamLobbyExample _lobby;
        public GameObject SearchMenu;
        public GameObject LobbyMenu;
        public GameObject LobbyContent;
        public GameObject LobbyInfoPrefab;
        public Button StartServerButton;
        public Button ConnectToServerButton;
        public Button StopServerButton;

        private Vector3 _cameraPosition;
        private Quaternion _cameraRotation;
        private Text _status;
        private Text _stopLabel;
        private (bool running, bool owner, bool migrating, bool active, int connections) _shown;
        private double _nextRefresh;

        private Stack<SteamLobbyButton> _lobbyPool = new Stack<SteamLobbyButton>();
        private List<SteamLobbyButton> _activeLobbyButtons = new List<SteamLobbyButton>();

        private SteamLobbyButton GetLobbyButton()
        {
            if (_lobbyPool.TryPop(out SteamLobbyButton button))
            {
                if (button == null)
                    return GetLobbyButton();
                return button;
            }
            var lobbyGO = Instantiate(LobbyInfoPrefab, LobbyContent.transform);
            return lobbyGO.GetComponent<SteamLobbyButton>();
        }

        private void Awake()
        {
            if (instance != null)
            {
                gameObject.SetActive(false);
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            GetComponentInChildren<EventSystem>(true).gameObject.SetActive(true);
            var camera = Camera.main;
            if (camera != null)
                camera.transform.GetPositionAndRotation(out _cameraPosition, out _cameraRotation);

            CreateSessionControls();
            SteamLobbyExample.OnLobbyEnteredEvent += JoinedLobby;
            SteamLobbyExample.OnLobbyLeftEvent += LeftLobby;
            SteamLobbyExample.OnLobbySearchStart += ClearLobbyList;
            SteamLobbyExample.OnLobbySearchFinished += UpdateLobbyList;
            SteamLobbyExample.OnGameServerShutdown += ResetLobbyCamera;
        }
        
        private void OnDestroy()
        {
            if (instance != this)
                return;

            SteamLobbyExample.OnLobbyEnteredEvent -= JoinedLobby;
            SteamLobbyExample.OnLobbyLeftEvent -= LeftLobby;
            SteamLobbyExample.OnLobbySearchStart -= ClearLobbyList;
            SteamLobbyExample.OnLobbySearchFinished -= UpdateLobbyList;
            SteamLobbyExample.OnGameServerShutdown -= ResetLobbyCamera;
            instance = null;
        }

        private void CreateSessionControls()
        {
            _stopLabel = StopServerButton.GetComponentInChildren<Text>(true);
            var font = _stopLabel.font;
            var resources = new DefaultControls.Resources { standard = StartServerButton.image.sprite };
            var header = CreateBar(SearchMenu.transform, 280, 70);
            var title = CreateLabel(header, font);
            title.text = "NETWORK MODE";
            title.rectTransform.sizeDelta = new Vector2(240, 50);
            title.rectTransform.anchoredPosition = new Vector2(-425, 0);

            var mode = DefaultControls.CreateDropdown(resources).GetComponent<Dropdown>();
            mode.name = "Network Mode";
            mode.transform.SetParent(header, false);
            mode.transform.localScale = Vector3.one * 1.7f;
            var modeRect = (RectTransform)mode.transform;
            modeRect.anchoredPosition = new Vector2(-105, 0);
            modeRect.sizeDelta = new Vector2(218, 30);
            mode.captionText.font = mode.itemText.font = font;
            mode.ClearOptions();
            mode.AddOptions(new List<string> { "Host/Client", "Shared P2P" });
            mode.SetValueWithoutNotify(_lobby.CreationMode == SteamLobbyMode.Shared ? 1 : 0);
            mode.template.GetComponentInChildren<Toggle>(true).graphic.color = new Color32(25, 126, 157, 255);
            var arrow = mode.transform.Find("Arrow").GetComponent<Image>();
            arrow.color = Color.black;
            arrow.rectTransform.sizeDelta = new Vector2(8, 2);
            arrow.rectTransform.localRotation = Quaternion.Euler(0, 0, -45);
            var stroke = new GameObject("Right", typeof(Image)).GetComponent<Image>();
            stroke.transform.SetParent(arrow.transform, false);
            stroke.color = arrow.color;
            stroke.rectTransform.sizeDelta = arrow.rectTransform.sizeDelta;
            stroke.rectTransform.anchoredPosition = new Vector2(3, 3);
            stroke.rectTransform.localRotation = Quaternion.Euler(0, 0, 90);

            var migration = DefaultControls.CreateToggle(resources).GetComponent<Toggle>();
            migration.name = "Host Migration";
            migration.transform.SetParent(header, false);
            migration.transform.localScale = Vector3.one * 1.7f;
            ((RectTransform)migration.transform).anchoredPosition = new Vector2(308, 0);
            migration.graphic.rectTransform.sizeDelta = new Vector2(12, 12);
            migration.graphic.color = new Color32(25, 126, 157, 255);
            var label = migration.GetComponentInChildren<Text>();
            label.font = font;
            label.color = Color.white;
            bool migrateHost = _lobby.CreationMode == SteamLobbyMode.HostMigration;

            void SelectMode(int index)
            {
                bool shared = index == 1;
                migration.interactable = !shared;
                migration.SetIsOnWithoutNotify(shared || migrateHost);
                label.text = shared ? "Auto migration" : "Host migration";
                _lobby.CreationMode = shared ? SteamLobbyMode.Shared
                    : migrateHost ? SteamLobbyMode.HostMigration : SteamLobbyMode.HostClient;
            }

            mode.onValueChanged.AddListener(SelectMode);
            migration.onValueChanged.AddListener(enabled =>
            {
                migrateHost = enabled;
                SelectMode(mode.value);
            });
            SelectMode(mode.value);

            StartServerButton.GetComponentInChildren<Text>(true).text = "START SESSION";
            _status = CreateLabel(CreateBar(LobbyMenu.transform, 72, 48), font);
        }

        private static RectTransform CreateBar(Transform parent, float y, float height)
        {
            var panel = new GameObject("Network Session", typeof(Image)).GetComponent<Image>();
            panel.transform.SetParent(parent, false);
            panel.color = new Color32(20, 32, 42, 235);
            panel.rectTransform.sizeDelta = new Vector2(1128, height);
            panel.rectTransform.anchoredPosition = new Vector2(0, y);
            return panel.rectTransform;
        }

        private static Text CreateLabel(RectTransform parent, Font font)
        {
            var text = new GameObject("Label", typeof(Text)).GetComponent<Text>();
            text.transform.SetParent(parent, false);
            text.rectTransform.sizeDelta = parent.sizeDelta;
            text.font = font;
            text.fontSize = 23;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            return text;
        }

        private void Update()
        {
            if (!SteamLobbyExample.CurrentLobby.IsValid() || Time.unscaledTimeAsDouble < _nextRefresh)
                return;
            _nextRefresh = Time.unscaledTimeAsDouble + 0.2;
            UpdateButtons(false);
        }

        private void UpdateButtons(bool force)
        {
            var session = _lobby.Session;
            var sandbox = _lobby.Sandbox;
            bool running = Network.IsRunning;
            bool owner = SteamLobbyExample.OwnsCurrentLobby;
            bool migrating = sandbox != null && sandbox.IsMigratingHost;
            int connections = sandbox != null ? sandbox.ConnectionCount : 0;
            var state = (running, owner, migrating, session.Active, connections);
            if (!force && state == _shown)
                return;
            _shown = state;

            StartServerButton.interactable = !running && owner;
            ConnectToServerButton.interactable = !running && !owner && session.Active;
            StopServerButton.interactable = running && !migrating;
            _stopLabel.text = owner ? "END SESSION" : session.Migrates ? "LEAVE SESSION" : "DISCONNECT";
            string role = migrating ? "Migrating host..." : !running ? "In lobby" : owner ? "Session host"
                : connections == 0 ? "Connecting..." : session.Shared ? "Peer" : "Client";
            _status.text = $"{session.Label}   /   {role}   /   Connections {connections}";
        }

        public void ClearLobbyList()
        {
            for (int i = 0; i < _activeLobbyButtons.Count; i++)
            {
                _activeLobbyButtons[i].gameObject.SetActive(false);
                _lobbyPool.Push(_activeLobbyButtons[i]);
            }
            _activeLobbyButtons.Clear();
        }

        public void UpdateLobbyList(List<CSteamID> LobbyList)
        {
            foreach (var lobby in LobbyList)
            {
                SteamLobbyButton lobbyButton = GetLobbyButton();
                _activeLobbyButtons.Add(lobbyButton);
                lobbyButton.gameObject.SetActive(true);
                lobbyButton.SetupButton(lobby);
            }
        }

        public void JoinedLobby(CSteamID lobby)
        {
            UpdateButtons(true);
            SearchMenu.SetActive(false);
            LobbyMenu.SetActive(true);
        }

        public void LeftLobby()
        {
            SearchMenu.SetActive(true);
            LobbyMenu.SetActive(false);
        }

        public void ResetLobbyCamera()
        {
            var camera = Camera.main;
            if (camera != null)
            {
                camera.transform.SetParent(null);
                camera.transform.SetPositionAndRotation(_cameraPosition, _cameraRotation);
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }
}
