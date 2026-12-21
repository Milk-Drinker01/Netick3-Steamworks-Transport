# Netick3-Steamworks-Transport

Steamworks.NET transports and a Steam lobby demo for Netick 3. The same scene supports host/client and shared peer-to-peer sessions.

## Requirements
- Unity 6000.3.19f1 with URP
- [Netick for GameObjects](https://github.com/NetickNetworking/NetickForGameObjects) and Unity Pipeline, installed through the package manifest
- [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET) 2025.163.0 and [SteamManager](https://github.com/rlabrecque/Steamworks.NET-SteamManager), excluded from Git

## Demo

1. On a fresh clone, import Steamworks.NET into `Assets/com.rlabrecque.steamworks.net` and SteamManager into `Assets/Scripts/Steamworks.NET`. Keep the original `.meta` files so Unity resolves the scene references.
2. Start Steam and open `Assets/NetickSteamworksDemo/SteamNetick.unity`. The included `steam_appid.txt` uses App ID 480.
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
4. Invite the original host back. Check that the returning player can move and shoot, then use **End Session** and **Start Session** to check the menu and camera reset.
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
