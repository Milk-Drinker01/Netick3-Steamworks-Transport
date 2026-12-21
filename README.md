# Netick3-Steamworks-Transport

Steamworks.NET transports and a Steam lobby demo for Netick 3. The same scene supports host/client and shared peer-to-peer sessions.

## Setup

Install Unity 6000.3.19f1, Git and the Steam desktop client. Make sure `git --version` works in a terminal. If you installed Git while Unity Hub was running, fully exit the Hub and restart it.

Open the cloned project in Unity. Package Manager installs [Netick for GameObjects 0.5.2](https://github.com/NetickNetworking/NetickForGameObjects/tree/5f0c931c787af32bce8f3fd2fd02d3e56a7ac9d6), [Steamworks.NET 2025.165.0](https://github.com/rlabrecque/Steamworks.NET/releases/tag/2025.165.0), Unity Pipeline and URP. The demo includes [SteamManager](Assets/Scripts/Steamworks.NET/SteamManager.cs) and its scene reference.

Keep `Packages/packages-lock.json` in Git so all peers use the same Netick revision. After updating Netick, restart the Unity Editor to load the new native library.

If you previously imported Steamworks.NET manually, move the old `Assets/com.rlabrecque.steamworks.net` folder outside the project before opening this version. Keep `Assets/Scripts/Steamworks.NET/SteamManager.cs` and its `.meta` file.

## Demo

1. Sign in to Steam. In the editor, SteamManager reads App ID 480 from the project's `steam_appid.txt` before initializing Steam.
2. Open `Assets/NetickSteamworksDemo/SteamNetick.unity` after Unity finishes importing the packages.
3. Press Play and select a network mode before creating a public, friends-only or private lobby. The demo starts a session when you create the lobby.
4. Join from a second machine with a different Steam account. Use the lobby list, a Steam invite or the `+connect_lobby` launch argument. The lobby supplies the mode, port and session ID.
5. Use WASD or the arrow keys to move, Left Shift to sprint, the mouse to look and left click to shoot. Escape releases the cursor for the lobby controls.

All players need the same build and Game Name filter on Steam Initializer. The demo uses `Netick3-Steamworks-Transport` and port 4050. Change the filter for your game when sharing App ID 480.

## Network modes

| Selection | Steam API | When the lobby owner leaves |
| --- | --- | --- |
| Host/Client (default) | SteamNetworkingSockets | The session ends. By default the clients leave the lobby. |
| Host/Client with Host migration checked | SteamNetworkingSockets | Steam chooses a new owner. Netick promotes that client and the others reconnect. |
| Shared P2P | SteamNetworkingMessages | The remaining peers keep their links. The new lobby owner takes over session duties automatically. |

In host/client, the host simulates the players and balls. In Shared P2P, each peer simulates its own player and shots. Players disappear when they leave. Balls they owned transfer to the session host. Shared P2P connects every pair of players and works best for small groups of trusted players.

Use **Leave Lobby** to leave a running session and allow migration. **End Session** stops the game for everyone and keeps the lobby open. Its owner can then use **Start Session**. Each start uses a fresh ID so an old connection cannot join the next game on the same port.

The demo allows 16 players. In host/client migration mode, Netick sends migration snapshots every second. The successor waits up to 10 seconds for members to reconnect. Clients wait up to 20 seconds for a new host. Adjust these values in `Assets/Netick/Resources/netickConfig.asset`.

## Checking migration with Steam

For a local Windows build, copy `steam_appid.txt` next to the executable before starting it outside Steam. Leave that file out of Steam depot uploads.

1. Run the same build on three machines with three different Steam accounts. Create a private lobby with Host migration enabled and invite the other two players.
2. Move each player and shoot a ball. The host should see two connections and each client should see one.
3. Have the host press Escape and choose **Leave Lobby**. Once Steam picks the next owner, the two remaining players should each have one connection, retain control of their own player and see the ball.
4. Invite the original host back. Check that the returning player can move, shoot and see the balls they fired before leaving. Repeat the handoff a few times. Then use **End Session** and **Start Session** to check the menu and camera reset.
5. Repeat with Shared P2P. All three peers should initially see two connections each.

## Using the transports

Initialize Steam before starting Netick and keep SteamManager active to dispatch callbacks. Use one Steam account per player. Assign the SteamworksTransport asset as the transport provider.

### Steam lobby

See [SteamLobbyExample](Assets/NetickSteamworksDemo/LobbyDemo/SteamLobbyExample.cs) for session startup and [SteamLobbySession](Assets/NetickSteamworksDemo/LobbyDemo/SteamLobbySession.cs) for the lobby data format.

- Pass the result of `provider.MakeLobbyTransport(lobby, sessionId, peerToPeer)` to `SandboxLaunchData.Transport`. Use the same nonzero session ID and port on all members.
- For host/client, start the lobby owner in `NetworkStartMode.Host` and the others in `NetworkStartMode.Client`. Enable `NetickConfig.HostMigration` on the host to allow takeover. Each member listens on the Steam virtual port so a successor can accept connections.
- For Shared P2P, start everyone in `NetworkStartMode.Peer`. Reserve the port number as a SteamNetworkingMessages channel for this session.
- The transports implement `ITransportRoom`. Netick publishes the session settings, connects members and follows Steam lobby ownership. Calling `MigrateHost` directly on a room session raises an exception.
- Use `sandbox.IdentityOf(player)` to read a player's Steam ID.

### Direct host/client

For a session without a Steam lobby, use the provider directly. This path has no automatic host migration.

```cs
var host = Netick.Unity.Network.StartAsHost(transport, 4050);
```

On the other machine, connect to the host's Steam ID.

```cs
var client = Netick.Unity.Network.StartAsClient(transport, hostSteamId.ToString(), 4050);
```

## Documentation
[Host/client migration](https://netick.net/docs/3/host-client/articles/host-migration) | [P2P migration](https://netick.net/docs/3/p2p/articles/host-migration) | [Steamworks.NET](https://steamworks.github.io/) | [Steam Networking Messages](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages)
