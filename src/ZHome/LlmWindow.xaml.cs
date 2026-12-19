using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZHome;

public partial class LlmWindow : WidgetWindow
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly SemaphoreSlim _gate = new(1, 1); // one start/stop at a time
    CancellationTokenSource _job = new();
    string _modelNames = "\0";
    bool _quiet, _polling;
    string? _error;

    internal LlmWindow(Settings settings)
    {
        InitializeComponent();
        Setup("Llm", settings, "Edit the model list...");
        _timer.Tick += async (_, _) => await PollAsync();
        Loaded += async (_, _) => { _timer.Start(); await PollAsync(); };
        Closed += (_, _) => _timer.Stop(); // a running model keeps running
    }

    internal override void Apply(Settings settings)
    {
        base.Apply(settings);
        string names = string.Join('\n', settings.Models.Select(m => $"{m.Name}|{m.Kind}|{m.Profile}|{m.Model}|{m.Note}"));
        if (names == _modelNames) return;
        _modelNames = names;
        Quietly(() =>
        {
            Models.ItemsSource = settings.Models;
            Models.SelectedItem = settings.Models.FirstOrDefault(m => m.Name == settings.SelectedModel) ?? settings.Models.FirstOrDefault();
        });
        Power.IsEnabled = Models.IsEnabled = settings.Models.Count > 0;
    }

    // ---------- what the user does ----------

    async void OnPower(object sender, RoutedEventArgs e)
    {
        if (!_quiet) await SwitchToAsync(Power.IsChecked == true ? Models.SelectedItem as ModelEntry : null);
    }

    async void OnModel(object sender, SelectionChangedEventArgs e)
    {
        if (_quiet || Models.SelectedItem is not ModelEntry model) return;
        Current.Change(s => s.SelectedModel = model.Name);
        _error = null;
        if (Power.IsChecked == true) await SwitchToAsync(model);
        else Show("Off", "Faint", Current.OffNote);
    }

    /// <summary>Stops what runs and loads <paramref name="model"/> (null = just off). A newer click cancels an older one.</summary>
    async Task SwitchToAsync(ModelEntry? model)
    {
        _job.Cancel();
        var job = _job = new CancellationTokenSource();
        _error = null;
        Show(model == null ? "Turning off..." : "Loading...", "Orange", model == null ? "" : model.IsStrata ? "This takes about a minute" : "");
        await _gate.WaitAsync();
        try
        {
            if (job.IsCancellationRequested) return;
            var models = Current.Models.ToList();
            _error = await Task.Run(() => LocalModels.StopOthersAsync(models, model));
            if (_error == null && model != null)
            {
                _error = await Task.Run(() => LocalModels.StartAsync(model, job.Token));
                if (_error == null) LocalModels.Running = model.Name;
            }
            else if (_error == null) LocalModels.Running = "";
        }
        catch (OperationCanceledException) { return; }
        finally { _gate.Release(); }
        if (!job.IsCancellationRequested) await PollAsync();
    }

    // ---------- what is really running ----------

    async Task PollAsync()
    {
        Vram.Text = await Task.Run(GpuMemory.Read);
        if (Current.Models.Count == 0) { Show("No models yet", "Faint", "Right-click to add them to the list"); return; }
        if (_polling || _gate.CurrentCount == 0) return; // busy starting or stopping: its own text stays
        _polling = true;
        try
        {
            var models = Current.Models.ToList();
            var preferred = (Models.SelectedItem as ModelEntry)?.Name ?? "";
            var (model, ready) = await Task.Run(() => LocalModels.FindRunningAsync(models, preferred));
            if (_gate.CurrentCount == 0) return;
            Quietly(() =>
            {
                Power.IsChecked = model != null;
                if (model != null) Models.SelectedItem = Current.Models.FirstOrDefault(m => m.Name == model.Name);
            });
            if (ready) LocalModels.Running = model!.Name;
            if (_error != null) Show("Didn't work", "Red", _error);
            else if (model == null) Show("Off", "Faint", Current.OffNote);
            else if (ready) Show("Ready", "Green", model.Note);
            else Show("Loading...", "Orange", "");
        }
        finally { _polling = false; }
    }

    void Show(string status, string brush, string note)
    {
        Status.Text = status;
        Dot.Fill = (Brush)FindResource(brush);
        Note.Text = note;
        Note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Quietly(Action change)
    {
        bool was = _quiet;
        _quiet = true;
        try { change(); } finally { _quiet = was; }
    }
}
