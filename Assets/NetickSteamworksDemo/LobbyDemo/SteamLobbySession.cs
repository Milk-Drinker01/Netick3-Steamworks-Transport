using System;
using System.Globalization;
using Steamworks;

public enum SteamLobbyMode
{
    HostClient,
    HostMigration,
    Shared
}

public readonly struct SteamLobbySession
{
    private const string Key = "Netick.Session.1";

    public readonly SteamLobbyMode Mode;
    public readonly ushort Port;
    public readonly ulong Id;

    public bool Active => Id != 0;
    public bool Migrates => Mode != SteamLobbyMode.HostClient;
    public bool Shared => Mode == SteamLobbyMode.Shared;
    public string Label => Mode switch
    {
        SteamLobbyMode.Shared => "Shared P2P",
        SteamLobbyMode.HostMigration => "Host/Client + Migration",
        _ => "Host/Client"
    };

    public SteamLobbySession(SteamLobbyMode mode, ushort port, ulong id = 0)
    {
        Mode = mode;
        Port = port;
        Id = id;
    }

    public SteamLobbySession Begin()
    {
        return new SteamLobbySession(Mode, Port, BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0));
    }

    public bool Publish(CSteamID lobby)
    {
        return SteamMatchmaking.SetLobbyData(lobby, Key, $"{(int)Mode}|{Port}|{Id:X16}");
    }

    public static bool TryRead(CSteamID lobby, out SteamLobbySession session)
    {
        session = default;
        string value = SteamMatchmaking.GetLobbyData(lobby, Key);
        if (string.IsNullOrEmpty(value))
            return false;

        string[] fields = value.Split('|');
        if (fields.Length != 3 || !byte.TryParse(fields[0], out byte mode) || mode > (byte)SteamLobbyMode.Shared
            || !ushort.TryParse(fields[1], out ushort port) || port == 0
            || !ulong.TryParse(fields[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id))
            return false;

        session = new SteamLobbySession((SteamLobbyMode)mode, port, id);
        return true;
    }
}
