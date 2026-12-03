using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScriptRipper.Core;

namespace ScriptRipper.App;

public partial class MainWindow : Window
{
    private ScriptCollection? collection;
    private string? lastOutput;
    private CancellationTokenSource? operation;
    private readonly Dictionary<string, string> disassemblies = new();
    private readonly Dictionary<string, string> sources = new();

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScriptRipper-CE",
        "settings.json");

    private string Extractor => Path.Combine(AppContext.BaseDirectory, "ScriptRipper.Extractor.exe");
    private ScriptEntry? Selected => Scripts.SelectedItem as ScriptEntry;

    public MainWindow()
    {
        InitializeComponent();
        OutputPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ScriptRipper-CE");
        try
        {
            if (File.Exists(SettingsPath))
            {
                var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(SettingsPath))!;
                GamePath.Text = saved.GetValueOrDefault("game", "");
                KeyPath.Text = saved.GetValueOrDefault("keys", "");
                OutputPath.Text = saved.GetValueOrDefault("output", OutputPath.Text);
                ArchiveFilter.Text = saved.GetValueOrDefault("archives", "");
                CrossmapPath.Text = saved.GetValueOrDefault("crossmap", "");
                ScanAll.IsChecked = saved.GetValueOrDefault("scanAll", "false") == "true";
                MakeSource.IsChecked = saved.GetValueOrDefault("makeSource", "true") != "false";
            }
        }
        catch (Exception ex)
        {
            AppendLog("Settings could not be read: " + ex.Message);
        }
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var tag = ((Button)sender).Tag?.ToString();
        if (tag == "keys")
        {
            var file = new OpenFileDialog
            {
                Title = "Choose a local game executable or dump",
                Filter = "Executable or dump|*.exe;*.bin;*.dmp|All files|*.*"
            };
            if (file.ShowDialog(this) == true)
                KeyPath.Text = file.FileName;
        }
        else if (tag == "crossmap")
        {
            var file = new OpenFileDialog
            {
                Title = "Choose a crossmap file",
                Filter = "Crossmap files|*.txt;*.h;*.hpp;*.csv|All files|*.*"
            };
            if (file.ShowDialog(this) == true)
                CrossmapPath.Text = file.FileName;
        }
        else
        {
            var folder = new OpenFolderDialog
            {
                Title = tag == "game" ? "Choose GTA V installation (Legacy or Enhanced)" : "Choose output parent folder"
            };
            if (folder.ShowDialog(this) == true)
                (tag == "game" ? GamePath : OutputPath).Text = folder.FolderName;
        }
    }

    private async void CheckKeysClick(object sender, RoutedEventArgs e)
    {
        await PerformAsync("Checking key material", async token =>
        {
            RequireExtractor();
            var target = KeyPath.Text.Trim();
            if (target.Length == 0 && Directory.Exists(GamePath.Text))
            {
                var enhanced = Path.Combine(GamePath.Text, "GTA5_Enhanced.exe");
                var legacy = Path.Combine(GamePath.Text, "GTA5.exe");
                if (File.Exists(enhanced))
                    target = enhanced;
                else if (File.Exists(legacy))
                    target = legacy;
            }
            if (target.Length == 0 || (!File.Exists(target) && !Directory.Exists(target)))
                throw new FileNotFoundException("Select an executable, dump, or key folder first.");

            AppendLog("Checking keys in: " + target);
            var lines = new List<string>();
            var exit = await ToolRunner.RunAsync(Extractor, ["--check-keys", target], AppContext.BaseDirectory, line =>
            {
                lock (lines) lines.Add(line);
            }, token);

            var jsonLine = lines.LastOrDefault(l => l.TrimStart().StartsWith('{'));
            if (jsonLine is null)
                throw new InvalidOperationException($"Key check failed (exit {exit}): {string.Join(" ", lines)}");

            using var doc = JsonDocument.Parse(jsonLine);
            var summary = doc.RootElement.GetProperty("summary").GetString() ?? "";
            var complete = doc.RootElement.GetProperty("complete").GetBoolean();
            var message = complete
                ? $"Key check passed: {summary}"
                : $"Incomplete key material: {summary}. Supply an unpacked executable dump or a folder containing gtav_*.dat key files.";

            AppendLog(message);
            Status.Text = complete ? "Keys verified" : "Incomplete key material";
            MessageBox.Show(this, message, "ScriptRipper-CE", MessageBoxButton.OK,
                complete ? MessageBoxImage.Information : MessageBoxImage.Warning);
        });
    }

    private async void GenerateCrossmapClick(object sender, RoutedEventArgs e)
    {
        var refDialog = new OpenFolderDialog { Title = "Select reference collection (e.g. Legacy scripts)" };
        if (refDialog.ShowDialog(this) != true)
            return;

        var targetDialog = new OpenFolderDialog { Title = "Select target collection (e.g. Enhanced or updated scripts)" };
        if (targetDialog.ShowDialog(this) != true)
            return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Save generated crossmap",
            Filter = "Crossmap text|*.txt|All files|*.*",
            FileName = "crossmap.txt"
        };
        if (saveDialog.ShowDialog(this) != true)
            return;

        var refPath = refDialog.FolderName;
        var targetPath = targetDialog.FolderName;
        var outputPath = saveDialog.FileName;

        await PerformAsync("Generating crossmap", async token =>
        {
            var report = await Task.Run(() =>
            {
                var reference = ScriptCollection.Open(refPath);
                var target = ScriptCollection.Open(targetPath);
                return Decompiler.CrossmapGenerator.GenerateFromScripts(
                    reference.Scripts.Where(s => s.Status == "ok").Select(s => (s.Name, s.FullPath)),
                    target.Scripts.Where(s => s.Status == "ok").Select(s => (s.Name, s.FullPath)),
                    outputPath);
            }, token);

            CrossmapPath.Text = report.OutputPath;
            var summary =
                $"Generated crossmap: {report.OutputPath}\n" +
                $"Matched {report.MatchedWholeScripts}/{report.ScriptsCompared} whole scripts, {report.MatchedFunctions} functions\n" +
                $"Natives: {report.MappedNatives} mapped, {report.DirectNatives} direct, " +
                $"{report.AmbiguousSkipped} ambiguous skipped, {report.UnmappedTargetNatives} unmapped";
            AppendLog(summary);
            Status.Text = $"Crossmap generated ({report.MappedNatives + report.DirectNatives} entries)";
            MessageBox.Show(this, summary, "ScriptRipper-CE", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Open extraction collection or decoded YSC folder" };
        if (dialog.ShowDialog(this) == true)
            await OpenCollectionAsync(dialog.FolderName);
    }

    public async Task OpenCollectionAsync(string location)
    {
        if (operation is not null)
            return;

        await PerformAsync("Opening collection", async token =>
        {
            var opened = await Task.Run(() => ScriptCollection.Open(location), token);
            SetCollection(opened);
        });
    }

    private void SetCollection(ScriptCollection value)
    {
        collection = value;
        lastOutput = value.Root;
        disassemblies.Clear();
        sources.Clear();
        foreach (var entry in value.Scripts.Where(s => s.SourcePath.Length > 0))
            sources[entry.FullPath] = entry.SourcePath;

        Search.Text = "";
        FilterScripts();
        AppendLog($"Opened {value.Root}\n{value.Summary}");
        Status.Text = value.Version.Length > 0 ? $"Collection - {value.Version}" : "Collection loaded";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint is not null)
            SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Scripts is not null)
            FilterScripts();
    }

    private void FilterScripts()
    {
        if (collection is null)
            return;

        var text = Search.Text.Trim();
        var filtered = collection.Scripts
            .Where(s => (s.Name + " " + s.Archive + " " + s.RelativePath).Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Scripts.ItemsSource = filtered;
        CollectionSummary.Text = $"{filtered.Length:N0} shown / {collection.Scripts.Count:N0} scripts - {collection.Version}";
    }

    private async void ScriptSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateActions();
        if (Selected is not { } s)
            return;

        SelectedTitle.Text = s.Name;
        Details.Text = $"{s.Name}\n\nArchive  {s.Archive}\nPath  {s.RelativePath}\nSize  {s.Size:N0} bytes\nExtraction  {s.Status}\nAnalysis  {s.AnalysisStatus}\nSHA-256  {s.Sha256}\n\n{s.Error}\n\n{Scripts.SelectedItems.Count} selected";
        Disassembly.Clear();
        SourceCode.Clear();

        try
        {
            if (disassemblies.TryGetValue(s.FullPath, out var asm))
            {
                Disassembly.Text = await ReadPreviewAsync(asm);
            }
            else if (collection is not null && s.Sha256.Length == 64 && s.Sha256.All(Uri.IsHexDigit))
            {
                var existing = Paths.ContainedFile(collection.Root, Path.Combine("analysis", s.Sha256 + ".ysc.txt"));
                if (File.Exists(existing))
                {
                    var preview = await ReadPreviewAsync(existing);
                    if (Selected == s)
                        Disassembly.Text = preview;
                }
            }

            if (sources.TryGetValue(s.FullPath, out var source))
            {
                var preview = await ReadPreviewAsync(source);
                if (Selected == s)
                    SourceCode.Text = preview;
            }
        }
        catch (Exception ex)
        {
            AppendLog("Preview: " + ex.Message);
        }
    }

    private async void ExtractClick(object sender, RoutedEventArgs e)
    {
        await PerformAsync("Extracting scripts", async token =>
        {
            RequireExtractor();
            if (!Directory.Exists(GamePath.Text))
                throw new DirectoryNotFoundException("Select the GTA installation first.");

            var run = Paths.NewRun(OutputPath.Text, "collection");
            lastOutput = run;

            var args = new List<string> { "--gta", GamePath.Text, "--output", run };
            if (!string.IsNullOrWhiteSpace(KeyPath.Text))
            {
                var keyFlag = Directory.Exists(KeyPath.Text) ? "--keys" : "--key-source";
                args.AddRange([keyFlag, KeyPath.Text]);
            }

            var requested = ArchiveFilter.Text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (requested.Length == 0 && ScanAll.IsChecked != true)
            {
                requested = new[] { "x64b.rpf", "x64w.rpf", "update/update.rpf", "update/update2.rpf" }
                    .Where(a => File.Exists(Path.Combine(GamePath.Text, a)))
                    .ToArray();
                if (requested.Length == 0)
                    throw new InvalidOperationException("Known script archives were not found. Select Scan every archive or enter an archive filter.");
            }

            foreach (var archive in requested)
                args.AddRange(["--archive", archive]);
            args.Add("--skip-archive-hashes");
            if (AnalyzeAll.IsChecked == true)
                args.Add("--analyze");

            AppendLog("New collection: " + run);
            var exit = await ToolRunner.RunAsync(Extractor, args, AppContext.BaseDirectory, AppendLog, token);
            if (exit != 0 && exit != 2)
                throw new InvalidOperationException($"Extractor failed (exit {exit}). Partial output preserved at {run}");

            SetCollection(await Task.Run(() => ScriptCollection.Open(run), token));
            if (exit == 2)
                AppendLog("Extraction completed with rejections. Check individual script details and manifest.json for archive errors.");

            Status.Text = exit == 2 ? "Completed with rejections - output preserved" : "Extraction complete";
            var namedRun = Paths.NewRun(OutputPath.Text, "scripts");
            await ProcessBatchAsync(collection!.Scripts.ToArray(), namedRun, MakeSource.IsChecked == true, token);
        });
    }

    private async void InspectClick(object sender, RoutedEventArgs e)
    {
        var selected = Scripts.SelectedItems.Cast<ScriptEntry>().ToArray();
        await PerformAsync("Disassembling scripts", async token =>
        {
            RequireExtractor();
            var run = Paths.NewRun(OutputPath.Text, "disassembly");
            lastOutput = run;
            Directory.CreateDirectory(run);

            foreach (var s in selected)
            {
                var snapshot = await SnapshotAsync(s, run, token);
                var result = Path.Combine(Path.GetDirectoryName(snapshot)!, "inspection");
                var exit = await ToolRunner.RunAsync(Extractor, ["--inspect", snapshot, "--output", result], run, AppendLog, token);
                if (exit != 0)
                {
                    AppendLog($"Rejected {s.Name}: exit {exit}");
                    continue;
                }
                disassemblies[s.FullPath] = Path.Combine(result, "disassembly.txt");
            }

            ScriptSelected(this, new SelectionChangedEventArgs(SelectorEvent(), Array.Empty<object>(), Array.Empty<object>()));
            PreviewTabs.SelectedIndex = 1;
            AppendLog("Disassembly saved: " + run);
        });
    }

    private async void DecompileClick(object sender, RoutedEventArgs e)
    {
        var selected = Scripts.SelectedItems.Cast<ScriptEntry>().ToArray();
        await PerformAsync("Decompiling scripts", async token =>
        {
            await ProcessBatchAsync(selected, Paths.NewRun(OutputPath.Text, "decompiled"), true, token);
        });
    }

    private async void ExportClick(object sender, RoutedEventArgs e)
    {
        var selected = Scripts.SelectedItems.Cast<ScriptEntry>().ToArray();
        await PerformAsync("Exporting scripts", async token =>
        {
            await ProcessBatchAsync(selected, Paths.NewRun(OutputPath.Text, "export"), false, token);
        });
    }

    private static RoutedEvent SelectorEvent() => System.Windows.Controls.Primitives.Selector.SelectionChangedEvent;

    private async Task ProcessBatchAsync(ScriptEntry[] entries, string run, bool generateSource, CancellationToken token)
    {
        lastOutput = run;
        Progress.IsIndeterminate = false;
        Progress.Maximum = entries.Length;
        Progress.Value = 0;

        var crossmap = string.IsNullOrWhiteSpace(CrossmapPath.Text) ? null : CrossmapPath.Text.Trim();
        AppendLog($"{(generateSource ? "Decompile" : "Export")} {entries.Length} scripts; {BatchProcessor.DefaultWorkers} CPU workers" +
                  (crossmap is not null ? $"; crossmap: {Path.GetFileName(crossmap)}" : "") + $". Output: {run}");
        await using var pool = new DecompilerPool(crossmapPath: crossmap);
        var results = await BatchProcessor.RunAsync(entries, run, pool.RunAsync, (done, total, result) => Dispatcher.BeginInvoke(() =>
        {
            Progress.Value = done;
            Status.Text = $"{done}/{total} - {result.Status}: {result.Name}";
            AppendLog($"{done}/{total} {result.Status}: {result.Name}");
        }), token, generateSource: generateSource);

        var byKey = new Dictionary<(string Name, string Archive), BatchResult>(results.Count);
        foreach (var r in results)
            byKey.TryAdd((r.Name, r.Archive), r);

        foreach (var plan in NamedScripts.Plan(entries))
        {
            if (byKey.TryGetValue((plan.Entry.Name, plan.Entry.Archive), out var result) && result.Source is { } source)
                sources[plan.Entry.FullPath] = Paths.ContainedFile(run, source);
        }

        ScriptSelected(this, new SelectionChangedEventArgs(SelectorEvent(), Array.Empty<object>(), Array.Empty<object>()));
        if (generateSource)
            PreviewTabs.SelectedIndex = 2;

        Status.Text = $"{results.Count(r => r.Status != "failed")}/{entries.Length} completed - {results.Count(r => r.Status == "failed")} failed";
        AppendLog(Status.Text + ". Named YSC: scripts/; C source: c/. " + run);
    }

    private static async Task<string> SnapshotAsync(ScriptEntry s, string run, CancellationToken token)
    {
        var folder = Path.Combine(run, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);

        var name = Path.GetFileName(s.Name.Replace('\\', '/'));
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (name.Length == 0 || !name.EndsWith(".ysc", StringComparison.OrdinalIgnoreCase))
            name = "script.ysc";

        var target = Path.Combine(folder, name);
        await ScriptCollection.VerifyAsync(s, token);
        await using (var input = File.OpenRead(s.FullPath))
        await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            await input.CopyToAsync(output, token);

        await ScriptCollection.VerifyAsync(s with { FullPath = target }, token);
        return target;
    }

    private async Task PerformAsync(string title, Func<CancellationToken, Task> action)
    {
        if (operation is not null)
            return;

        operation = new CancellationTokenSource();
        UpdateActions();
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Status.Text = title;

        try
        {
            SaveSettings();
            await action(operation.Token);
            if (Status.Text == title)
                Status.Text = "Completed";
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Cancelled - partial output preserved";
            AppendLog(Status.Text);
        }
        catch (Exception ex)
        {
            Status.Text = "Operation failed";
            AppendLog(ex.Message);
            MessageBox.Show(this, ex.Message, "ScriptRipper-CE", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            operation.Dispose();
            operation = null;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            UpdateActions();
        }
    }

    private void UpdateActions()
    {
        var idle = operation is null;
        SetupPanel.IsEnabled = idle;
        Search.IsEnabled = idle;
        Scripts.IsEnabled = idle;
        InspectButton.IsEnabled = DecompileButton.IsEnabled = ExportButton.IsEnabled = idle && Scripts.SelectedItems.Count > 0;
        CancelButton.IsEnabled = !idle;
    }

    private void RequireExtractor()
    {
        if (!File.Exists(Extractor))
            throw new FileNotFoundException("Build the native extractor with scripts/Build.ps1 first.", Extractor);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void RevealClick(object sender, RoutedEventArgs e)
    {
        var path = lastOutput ?? OutputPath.Text;
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                ArgumentList = { Path.GetFullPath(path) },
                UseShellExecute = true
            });
        }
    }

    private void AppendLog(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(line));
            return;
        }
        if (Log.Text.Length > 100000)
            Log.Text = Log.Text[^50000..];
        Log.AppendText(line + Environment.NewLine);
        Log.ScrollToEnd();
    }

    private void SaveSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var values = new Dictionary<string, string>
        {
            ["game"] = GamePath.Text,
            ["keys"] = KeyPath.Text,
            ["output"] = OutputPath.Text,
            ["archives"] = ArchiveFilter.Text,
            ["crossmap"] = CrossmapPath.Text,
            ["scanAll"] = ScanAll.IsChecked == true ? "true" : "false",
            ["makeSource"] = MakeSource.IsChecked == true ? "true" : "false"
        };
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(values));
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (operation is not null)
        {
            operation.Cancel();
            e.Cancel = true;
            Status.Text = "Cancelling worker; close again when it stops.";
            return;
        }
        try
        {
            SaveSettings();
        }
        catch (IOException)
        {
        }
    }

    private static async Task<string> ReadPreviewAsync(string path)
    {
        using var reader = File.OpenText(path);
        var buffer = new char[250001];
        var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
        return new string(buffer, 0, Math.Min(length, 250000)) +
               (length <= 250000 ? "" : "\n\n[Preview truncated. Full output is saved on disk.]");
    }
}
