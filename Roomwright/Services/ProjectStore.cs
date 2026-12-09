using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Presentation;

namespace Roomwright.Services;

/// <summary>
/// Autosave to the app's local folder. Saves are debounced so a burst of edits writes once, and
/// written to a temporary file first so a crash mid-write never leaves a half-written project.
/// </summary>
public sealed class ProjectStore
{
    private const string FileName = "roomwright.project.json";
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(700);
    private CancellationTokenSource? _pending;

    private static string Folder => Windows.Storage.ApplicationData.Current.LocalFolder.Path;

    private static string FilePath => Path.Combine(Folder, FileName);

    /// <summary>Note for the user when the saved file could not be read; null when loading was clean.</summary>
    public string? LoadProblem { get; private set; }

    public Project? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }
            return ProjectJson.Deserialize(File.ReadAllText(FilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or InvalidDataException)
        {
            try
            {
                File.Copy(FilePath, Path.Combine(Folder, "roomwright.project.bak.json"), overwrite: true);
            }
            catch (IOException)
            {
                // Keeping the backup is best effort; the original file stays where it was.
            }
            LoadProblem = "Your last project couldn't be read, so the sample opened instead. The damaged file was kept as roomwright.project.bak.json.";
            return null;
        }
    }

    public async Task SaveSoonAsync(Project project, Action<SaveState> report)
    {
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        try
        {
            await Task.Delay(Debounce, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        report(SaveState.Saving);
        try
        {
            var json = ProjectJson.Serialize(project);
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            await File.WriteAllTextAsync(temp, json, CancellationToken.None);
            File.Move(temp, FilePath, overwrite: true);
            if (!cts.IsCancellationRequested)
            {
                report(SaveState.Saved);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report(SaveState.Failed);
        }
    }
}
