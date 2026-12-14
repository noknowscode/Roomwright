using System.Collections.ObjectModel;
using Roomwright.Core.Model;
using Roomwright.Core.Rendering;

namespace Roomwright.Presentation;

public enum RenderAspect { Landscape, Wide, Portrait, Square }

public enum RenderState { Idle, Preparing, Tracing, Denoising, Done, Cancelled, Failed }

/// <summary>A finished render kept in the session's results strip.</summary>
public sealed record RenderShot(int Number, string ViewName, string SchemeName, RenderResult Result)
{
    public string Title => $"Render {Number}";

    public string Caption => $"{SchemeName} · {ViewName}";

    public string Details =>
        $"{Result.Settings.Quality} · {Result.Settings.SizeLabel} · {Result.Passes} samples per pixel · {RenderViewModel.Clock(Result.Elapsed)}"
        + (Result.Cancelled ? " · stopped early" : "");
}

/// <summary>
/// The Render stage: quality and framing choices, the running job and its progress, and the results
/// strip with compare. Renders read an immutable snapshot of the committed design, so editing can go
/// on while a render runs; only one render runs at a time.
/// </summary>
public sealed partial class RenderViewModel : ObservableObject
{
    private readonly EditorViewModel _editor;
    private CancellationTokenSource? _cancel;
    private (CameraPose Pose, string ViewName)? _last;
    private int _shotNumber;
    /// <summary>Measured speed of this machine relative to the built-in estimate, refined after each render.</summary>
    private double _speedScale = 1;

    public RenderViewModel(EditorViewModel editor)
    {
        _editor = editor;
        // Both live as long as the page, so the subscriptions need no teardown.
        _editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.Stage) or nameof(EditorViewModel.HasSection))
            {
                NotifyWorkspace();
            }
        };
        Shots.CollectionChanged += (_, _) => NotifyWorkspace();
    }

    // The browser traces on one interpreted thread, about 40 times slower: start it at Draft.
    [ObservableProperty] public partial RenderQuality Quality { get; set; } = OperatingSystem.IsBrowser() ? RenderQuality.Draft : RenderQuality.Standard;
    [ObservableProperty] public partial RenderAspect Aspect { get; set; } = RenderAspect.Landscape;
    [ObservableProperty] public partial bool StraightVerticals { get; set; } = true;

    [ObservableProperty] public partial RenderState State { get; set; }
    [ObservableProperty] public partial double Fraction { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "Ready";
    [ObservableProperty] public partial string DetailText { get; set; } = "";

    /// <summary>The progressive (noisy) preview while a render runs.</summary>
    [ObservableProperty] public partial RenderFrame? Live { get; set; }

    /// <summary>The result on screen; with <see cref="CompareWith"/> set, the two share a wipe.</summary>
    [ObservableProperty] public partial RenderShot? Shown { get; set; }
    [ObservableProperty] public partial RenderShot? CompareWith { get; set; }

    /// <summary>True while the workspace shows a render; false while composing in the 3D view.</summary>
    [ObservableProperty] public partial bool ShowingResult { get; set; }

    partial void OnShowingResultChanged(bool value) => NotifyWorkspace();

    /// <summary>Shows the image before denoising, so the denoiser's work is visible.</summary>
    [ObservableProperty] public partial bool ShowNoisy { get; set; }

    public ObservableCollection<RenderShot> Shots { get; } = [];

    public bool IsBusy => State is RenderState.Preparing or RenderState.Tracing or RenderState.Denoising;

    // ── Workspace: the result over the 3D view, the strip and the camera bar ─

    /// <summary>The render on screen, over the camera it was framed from; only in the Render stage.</summary>
    public bool ShowsResult => _editor.IsRender && ShowingResult;

    /// <summary>Overview, eye level and walk frame the 3D view, so they step aside while a render is on screen.</summary>
    public bool ShowsCameraPresets => !ShowsResult;

    public bool ShowsResultsStrip => _editor.IsRender && Shots.Count > 0;

    public bool ShowsLastRender => ShowsResultsStrip && !ShowsResult;

    public bool ShowsSectionButton => _editor.HasSection && !ShowsResult;

    private void NotifyWorkspace()
    {
        OnPropertyChanged(nameof(ShowsResult));
        OnPropertyChanged(nameof(ShowsCameraPresets));
        OnPropertyChanged(nameof(ShowsResultsStrip));
        OnPropertyChanged(nameof(ShowsLastRender));
        OnPropertyChanged(nameof(ShowsSectionButton));
    }

    public double AspectRatio => Ratio(Aspect);

    public static double Ratio(RenderAspect a) => a switch
    {
        RenderAspect.Wide => 16 / 9.0,
        RenderAspect.Portrait => 4 / 5.0,
        RenderAspect.Square => 1,
        _ => 3 / 2.0,
    };

    public static string Label(RenderAspect a) => a switch
    {
        RenderAspect.Wide => "16:9",
        RenderAspect.Portrait => "4:5",
        RenderAspect.Square => "1:1",
        _ => "3:2",
    };

    public RenderSettings Settings => RenderSettings.For(Quality, AspectRatio);

    /// <summary>"about 25 s" for a preset on this machine.</summary>
    public string EstimateFor(RenderQuality quality)
    {
        var s = RenderSettings.For(quality, AspectRatio);
        return "about " + Duration(TimeSpan.FromSeconds(PredictSeconds(s) * _speedScale));
    }

    private static double PredictSeconds(RenderSettings s)
    {
        // Single-thread cost per path, measured on the sample apartment (optimized build), plus the
        // denoiser and the scene preparation. The browser's interpreter measured about 40x slower.
        var browser = OperatingSystem.IsBrowser();
        var microsecondsPerPath = 1.2 + 1.1 * s.MaxBounces;
        var threads = browser ? 1.0 / 40 : RenderJob.Workers * 0.95;
        var prepareSeconds = browser ? 40 : 1;
        return prepareSeconds + (double)s.Width * s.Height * (s.Passes + 0.6) * microsecondsPerPath / 1e6 / threads;
    }

    partial void OnStateChanged(RenderState value) => OnPropertyChanged(nameof(IsBusy));

    partial void OnAspectChanged(RenderAspect value) => OnPropertyChanged(nameof(AspectRatio));

    // ── Running ─────────────────────────────────────────────────────────────

    public async Task RenderAsync(CameraPose pose, string viewName)
    {
        if (IsBusy)
        {
            return;
        }
        _last = (pose, viewName);
        var doc = _editor.Committed;
        var settings = Settings;
        var scheme = doc.ActiveScheme.Name;
        _cancel = new CancellationTokenSource();
        Live = null;
        ShowNoisy = false;
        CompareWith = null;
        ShowingResult = true;
        State = RenderState.Preparing;
        Fraction = 0;
        StatusText = "Preparing the scene";
        DetailText = $"{settings.Quality} · {settings.SizeLabel} · {settings.Passes} passes";

        var progress = new Progress<RenderProgress>(OnProgress);
        try
        {
            var result = await RenderJob.RunAsync(doc, pose, StraightVerticals, settings, progress, _cancel.Token);
            var predicted = PredictSeconds(settings) * result.Passes / settings.Passes;
            if (!result.Cancelled && predicted > 0.5)
            {
                _speedScale = 0.5 * _speedScale + 0.5 * (result.Elapsed.TotalSeconds / predicted);
            }
            var shot = new RenderShot(++_shotNumber, viewName, scheme, result);
            Shots.Insert(0, shot);
            Shown = shot;
            Live = null;
            // A stopped render keeps its partial bar: the share of passes it actually traced.
            Fraction = result.Cancelled ? (double)result.Passes / settings.Passes : 1;
            State = result.Cancelled ? RenderState.Cancelled : RenderState.Done;
            StatusText = result.Cancelled
                ? $"Stopped · kept {result.Passes} of {settings.Passes} passes"
                : $"Done in {Clock(result.Elapsed)}";
            DetailText = shot.Details;
            OnPropertyChanged(nameof(Settings));
            if (_editor.Stage != Stage.Render)
            {
                _editor.ShowToast($"{shot.Title} is ready", "View", () => _editor.Stage = Stage.Render);
            }
        }
        catch (OperationCanceledException)
        {
            State = RenderState.Cancelled;
            Fraction = 0;
            Live = null;
            StatusText = "Cancelled before the first pass";
            DetailText = "Nothing was traced yet. Render again when ready.";
            ShowingResult = Shown is not null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Render failed: {ex}");
            State = RenderState.Failed;
            Live = null;
            StatusText = "The render failed";
            DetailText = ex.Message;
            ShowingResult = Shown is not null;
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
        }
    }

    private void OnProgress(RenderProgress p)
    {
        if (!IsBusy)
        {
            return;
        }
        Fraction = p.Fraction;
        switch (p.Phase)
        {
            case RenderPhase.Preparing:
                State = RenderState.Preparing;
                StatusText = "Preparing the scene";
                break;
            case RenderPhase.Tracing:
                State = RenderState.Tracing;
                StatusText = $"Tracing · pass {p.Pass} of {p.Passes}";
                DetailText = $"{Clock(p.Elapsed)} elapsed" + (p.Remaining is { } r ? $" · about {Duration(r)} left" : "");
                if (p.Preview is { } preview)
                {
                    Live = preview;
                }
                break;
            case RenderPhase.Denoising:
                State = RenderState.Denoising;
                StatusText = "Denoising";
                DetailText = $"{Clock(p.Elapsed)} elapsed · {p.Pass} samples per pixel";
                break;
        }
    }

    /// <summary>Stops after the pass in flight; completed passes are kept and finished.</summary>
    public void Cancel()
    {
        if (_cancel is { IsCancellationRequested: false } c)
        {
            c.Cancel();
            StatusText = "Stopping after this pass";
        }
    }

    public Task RetryAsync() => _last is { } l ? RenderAsync(l.Pose, l.ViewName) : Task.CompletedTask;

    // ── Results ─────────────────────────────────────────────────────────────

    /// <summary>Shows a result; in compare mode, the clicked result becomes the other side of the wipe.</summary>
    public void Pick(RenderShot shot)
    {
        if (CompareWith is not null && Shown is not null && shot != Shown)
        {
            CompareWith = shot;
        }
        else
        {
            Shown = shot;
            if (CompareWith == shot)
            {
                CompareWith = null;
            }
        }
        ShowingResult = true;
        if (!IsBusy)
        {
            DetailText = shot.Details;
            StatusText = shot.Title + (shot.Result.Cancelled ? " · stopped early" : "");
        }
    }

    /// <summary>Starts or ends compare: the shown render against the next most recent one.</summary>
    public void ToggleCompare()
    {
        if (CompareWith is not null)
        {
            CompareWith = null;
            return;
        }
        if (Shown is null)
        {
            return;
        }
        CompareWith = Shots.FirstOrDefault(s => s != Shown);
    }

    public void Remove(RenderShot shot)
    {
        var index = Shots.IndexOf(shot);
        if (index < 0)
        {
            return;
        }
        Shots.RemoveAt(index);
        if (CompareWith == shot)
        {
            CompareWith = null;
        }
        if (Shown == shot)
        {
            Shown = CompareWith ?? Shots.FirstOrDefault();
            CompareWith = null;
            ShowingResult = Shown is not null && ShowingResult;
        }
        _editor.ShowToast($"Removed {shot.Title}", "Undo", () =>
        {
            Shots.Insert(Math.Min(index, Shots.Count), shot);
            Shown = shot;
            ShowingResult = true;
        });
    }

    // ── Formatting ──────────────────────────────────────────────────────────

    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public static string Duration(TimeSpan t) => t.TotalSeconds < 60
        ? $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} s"
        : t.TotalMinutes < 60 ? $"{(int)Math.Round(t.TotalMinutes)} min" : $"{t.TotalHours:0.#} h";
}
