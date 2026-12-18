using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

internal readonly record struct GameIdentity(int Pid, long Created);
internal sealed record GameTarget(GameIdentity Identity, string Name);
internal readonly record struct GameObservation(GameTarget? Foreground, bool CurrentAlive);

// Only the foreground window can acquire a target. Brief focus changes keep the layout,
// but a recycled PID must never inherit either the previous title or its measurements.
internal sealed class GameSelection
{
    private GameIdentity? pending;
    private long since, lastObservation, lastActive;
    internal GameTarget? Current { get; private set; }

    internal void Observe(GameObservation sample, long nowMs)
    {
        if (nowMs - lastObservation > 2000)
        {
            Current = null;
            pending = null;
        }
        lastObservation = nowMs;
        GameTarget? next = sample.Foreground;
        if (Current is { } current && (!sample.CurrentAlive ||
            (next?.Identity.Pid == current.Identity.Pid && next.Identity != current.Identity)))
            Current = null;

        if (next != null && next.Identity == Current?.Identity)
        {
            pending = null;
            lastActive = nowMs;
            return;
        }

        if (nowMs - lastActive >= 2500) Current = null;
        if (pending != next?.Identity)
        {
            pending = next?.Identity;
            since = nowMs;
        }
        if (next != null && nowMs - since >= (Current == null ? 1000 : 1500))
        {
            Current = next;
            lastActive = nowMs;
            pending = null;
        }
    }
}

internal static class GameWindowProbe
{
    private const uint QueryLimitedAndSynchronize = 0x00101000;
    private const uint WaitTimeout = 258, Owner = 4, Cloaked = 14;

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs2"] = "Counter-Strike 2", ["dota2"] = "Dota 2", ["eldenring"] = "Elden Ring",
        ["cyberpunk2077"] = "Cyberpunk 2077", ["gta5"] = "Grand Theft Auto V",
        ["gta5_enhanced"] = "Grand Theft Auto V", ["fortniteclient-win64-shipping"] = "Fortnite",
        ["valorant-win64-shipping"] = "VALORANT", ["overwatch"] = "Overwatch",
        ["tslgame"] = "PUBG: BATTLEGROUNDS", ["League of Legends"] = "League of Legends",
        ["r5apex"] = "Apex Legends", ["RDR2"] = "Red Dead Redemption 2", ["bg3"] = "Baldur’s Gate 3",
        ["bg3_dx11"] = "Baldur’s Gate 3", ["Minecraft.Windows"] = "Minecraft", ["RobloxPlayerBeta"] = "Roblox"
    };

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "GameOverlayUI", "EpicWebHelper", "RiotClientServices",
        "RiotClientUx", "Battle.net", "UbisoftConnect", "upc", "EADesktop", "GalaxyClient", "GalaxyClientService",
        "chrome", "firefox", "msedge", "opera", "brave", "vivaldi", "obs32", "obs64", "Discord",
        "explorer", "ApplicationFrameHost", "WindowsTerminal", "pwsh", "dotnet", "ThermalrightScreen", "ScreenEditor", "JungleScreen",
        "Taskmgr", "GameBar", "GameBarFTServer", "NVIDIA Share", "nvcplui", "RTSS", "CapFrameX", "IntelPresentMon",
        "OCCT", "HWiNFO64", "MSIAfterburner", "GPU-Z", "Unity", "UnrealEditor", "UE4Editor", "blender",
        "wallpaper32", "wallpaper64", "dwm", "cmd", "powershell", "vrmonitor", "vrserver", "vrcompositor",
        "vrstartup", "vrdashboard", "LosslessScaling", "PlayGTAV", "start_protected_game", "uninstall"
    };

    private static readonly HashSet<string> Utilities = new(StringComparer.OrdinalIgnoreCase)
    {
        "SteamVR", "Steamworks Shared", "Lossless Scaling", "OBS Studio", "wallpaper_engine",
        "Wallpaper Engine", "Blender", "Steam Controller Configs", "Launcher", "DirectXRedist"
    };

    private static readonly string[] Libraries =
    [
        @"\steamapps\common\", @"\Epic Games\", @"\GOG Games\", @"\XboxGames\",
        @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\GOG Galaxy\Games\"
    ];

    // Never use arbitrary window captions (which can include documents, URLs and player names).
    internal static string? GameName(string executable)
    {
        string path = executable.Replace('/', '\\');
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        string name = Path.GetFileNameWithoutExtension(path);
        if (Excluded.Contains(name) || name.Contains("launcher", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("overlay", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("updater", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("helper", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (string library in Libraries)
        {
            int index = path.IndexOf(library, StringComparison.OrdinalIgnoreCase);
            if (index < 0) continue;
            int start = index + library.Length;
            int end = path.IndexOf('\\', start);
            if (end <= start) return null;
            string folder = path[start..end].Trim();
            if (folder.Length == 0 || Utilities.Contains(folder) ||
                folder.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                return null;
            return Known.GetValueOrDefault(name) ?? folder.Replace('_', ' ');
        }
        if (Known.TryGetValue(name, out string? title)) return title;
        const string suffix = "-Win64-Shipping";
        if (path.Contains(@"\Binaries\Win64\", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length)
            return name[..^suffix.Length].Replace('_', ' ');
        return null;
    }

    internal static GameObservation Read(GameTarget? current)
    {
        GameTarget? next = Foreground(current);
        return new(next, current != null && (next?.Identity == current.Identity || IsAlive(current.Identity)));
    }

    private static GameTarget? Foreground(GameTarget? current)
    {
        nint window = GetForegroundWindow();
        if (window == 0 || !IsWindowVisible(window) || IsIconic(window) || GetWindow(window, Owner) != 0 ||
            GetWindowThreadProcessId(window, out int pid) == 0 || pid <= 0 || pid == Environment.ProcessId ||
            (DwmGetWindowAttribute(window, Cloaked, out int hidden, sizeof(int)) == 0 && hidden != 0))
            return null;
        using var handle = OpenProcess(QueryLimitedAndSynchronize, false, pid);
        if (Created(handle) is not long created) return null;
        var identity = new GameIdentity(pid, created);
        if (current?.Identity == identity) return current;

        var path = new StringBuilder(1024);
        int length = path.Capacity;
        if (!QueryFullProcessImageName(handle, 0, path, ref length) ||
            GameName(path.ToString()) is not string title ||
            window != GetForegroundWindow() || GetWindowThreadProcessId(window, out int check) == 0 || check != pid)
            return null;
        return new(identity, title);
    }

    internal static bool IsAlive(GameIdentity identity)
    {
        using var handle = OpenProcess(QueryLimitedAndSynchronize, false, identity.Pid);
        return Created(handle) == identity.Created;
    }

    private static long? Created(SafeProcessHandle handle) =>
        !handle.IsInvalid && WaitForSingleObject(handle, 0) == WaitTimeout &&
        GetProcessTimes(handle, out long created, out _, out _, out _) && created > 0 ? created : null;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation,
        out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process, uint flags, StringBuilder executable, ref int length);
}
