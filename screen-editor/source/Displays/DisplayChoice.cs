using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace JungleScreen;

// A choice is a hint, never a path to open or consent to start on launch.
internal sealed record DisplayChoice(string Key, int Rotation = 0, bool Fill = false, bool Adaptive = true)
{
    internal static string KeyFor(string family, string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(family + "\n" + path.ToUpperInvariant())));

    internal bool Valid => Key is { Length: 64 } && Key.All(char.IsAsciiHexDigitUpper)
        && Rotation is 0 or 90 or 180 or 270;
}

internal sealed class DisplayStore(string file, string? legacyFile = null)
{
    private const int MaxBytes = 64 * 1024;
    private enum LoadState { Initial, Ready, Failed }
    private sealed record SavedDisplays(int Version, string? SelectedKey, DisplayChoice[] Screens);
    private readonly Dictionary<string, DisplayChoice> choices = new(StringComparer.Ordinal);
    private string? selectedKey;
    private LoadState state;

    internal static DisplayStore Local()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenEditor");
        return new(Path.Combine(dir, "display-v2.json"), Path.Combine(dir, "display.json"));
    }

    internal string? Error { get; private set; }
    internal bool ReadFailed => state == LoadState.Failed;
    internal DisplayChoice? Find(string key) => choices.GetValueOrDefault(key);

    // File.Exists also returns false for access errors. Only a missing file permits fallback.
    private static FileStream? OpenIfPresent(string path)
    {
        try { return File.OpenRead(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal DisplayChoice? Load()
    {
        Error = null;
        choices.Clear();
        selectedKey = null;
        try
        {
            var selected = Read();
            selectedKey = selected?.Key;
            state = LoadState.Ready;
            return selected;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            choices.Clear();
            state = LoadState.Failed;
            Error = "Не удалось прочитать параметры экрана.";
            return null;
        }
    }

    private DisplayChoice? Read()
    {
        // Never revive a forgotten target or use a stale backup when a v2 file is damaged.
        using var input = OpenIfPresent(file);
        if (input == null)
        {
            using var legacy = legacyFile == null ? null : OpenIfPresent(legacyFile);
            if (legacy == null) return null;
            if (legacy.Length > 1024 || JsonSerializer.Deserialize<DisplayChoice>(legacy) is not { Valid: true } old)
                throw new JsonException();
            choices.Add(old.Key, old);
            return old;
        }
        if (input.Length > MaxBytes || JsonSerializer.Deserialize<SavedDisplays>(input) is not { Version: 2, Screens: not null } saved)
            throw new JsonException();
        foreach (var screen in saved.Screens)
            if (screen is not { Valid: true } || !choices.TryAdd(screen.Key, screen))
                throw new JsonException();
        if (saved.SelectedKey == null) return null;
        if (!choices.TryGetValue(saved.SelectedKey, out var selected)) throw new JsonException();
        return selected;
    }

    internal void Save(DisplayChoice? choice)
    {
        if (choice is { Valid: false }) throw new ArgumentException("Некорректный выбор.", nameof(choice));
        if (state == LoadState.Initial) Load();
        // A failed read is not an empty profile. Only an explicit reload can unlock writes.
        if (ReadFailed) return;
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (choice != null) choices[choice.Key] = choice;
            else if (selectedKey != null) choices.Remove(selectedKey);
            selectedKey = choice?.Key;
            // Persist an empty selection as well, so legacy settings stay forgotten.
            var data = JsonSerializer.SerializeToUtf8Bytes(new SavedDisplays(2, selectedKey, choices.Values.ToArray()));
            if (data.Length > MaxBytes) throw new IOException();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, file, overwrite: true);
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = "Не удалось сохранить выбор экрана.";
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

// Only transient failures in an explicitly started session are eligible for recovery.
// A fresh identity exchange is mandatory on every reconnect.
internal sealed class DisplayRecovery
{
    private int failures;
    private long notBefore;
    internal string? Key { get; private set; }
    internal bool Waiting => Key != null;

    internal void Stop()
    {
        Key = null;
        failures = 0;
    }

    internal void Failed(string? key, Exception? error, long now)
    {
        if (key == null || error is not (IOException or TimeoutException) ||
            error is DisplayInUseException || error.InnerException is UnauthorizedAccessException)
        {
            Stop();
            return;
        }
        Key = key;
        notBefore = now + (2000L << Math.Min(failures++, 4));
    }

    internal bool Ready(string? presentKey, long now) => Key != null && Key == presentKey && now >= notBefore;
}
