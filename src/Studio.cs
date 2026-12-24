using Microsoft.Win32;
using NAudio.Wave;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace ReunionLocale;

public partial class MainWindow
{
    readonly ObservableCollection<string> queue = [];
    readonly string queueFile = Path.Combine(Store.Root, "import-queue.json");
    List<Meeting> library = [];
    bool finalizing, processing;
    int refreshId;

    void InitializeStudio()
    {
        Jobs.ItemsSource = queue;
        try
        {
            foreach (var file in Store.Read<string[]>(queueFile) ?? [])
                queue.Add(file);
        }
        catch (Exception ex) { Error(ex); }
        SetBusy(false);
    }

    void Prepare(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 1;
    void ToImports(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 5;
    void ToLibrary(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 3;

    async void LoadHistory()
    {
        int request = ++refreshId;
        string folder = settings.Storage;
        try
        {
            var results = await Task.Run(() => Store.History(folder));
            await Dispatcher.InvokeAsync(() =>
            {
            if (request != refreshId) return;
            library = results;
            Recent.ItemsSource = results.Take(3);
            EmptyLibrary.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FilterHistory();
            });
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    void FilterHistory() => History.ItemsSource = library.Where(m =>
        m.Title.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) &&
        (FilterDate.SelectedDate == null || m.Created.Date == FilterDate.SelectedDate) &&
        (FilterState.SelectedIndex <= 0 || (FilterState.SelectedIndex == 1) == (m.State == "Transcrite"))).ToList();

    void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (History != null) FilterHistory();
    }

    void ListenAt(object sender, RoutedEventArgs e)
    {
        Transcript.SelectedItem = ((Button)sender).DataContext;
        PlaySegment(sender, e);
    }

    void FindText(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || current == null) return;
        var query = ((TextBox)sender).Text.Trim();
        var rows = current.Segments;
        int offset = Transcript.SelectedIndex + 1;
        var found = rows.Skip(offset).Concat(rows.Take(offset)).FirstOrDefault(row =>
            row.Text.Contains(query,StringComparison.CurrentCultureIgnoreCase));
        if (found == null) { Report("Aucun passage trouvé."); return; }
        Transcript.SelectedItem = found;
        Transcript.ScrollIntoView(found);
    }

    void MeterChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var wave = sender == MicLevel ? MicWave : PcWave;
        if (wave == null) return;
        if (session == null && monitor == null) { wave.Children.Clear(); return; }
        foreach (UIElement bar in wave.Children) Canvas.SetLeft(bar,Canvas.GetLeft(bar)-5);
        while (wave.Children.Count > 0 && Canvas.GetLeft(wave.Children[0]) < 0)
            wave.Children.RemoveAt(0);
        var sample = new System.Windows.Shapes.Rectangle
        {
            Width=3, Height=2+52*Math.Sqrt(Math.Clamp(e.NewValue,0,1)),
            RadiusX=2, RadiusY=2, Fill=System.Windows.Media.Brushes.Teal
        };
        Canvas.SetTop(sample,(56-sample.Height)/2);
        Canvas.SetLeft(sample,Math.Max(0,wave.ActualWidth-4));
        wave.Children.Add(sample);
    }

    void SearchHistory(object sender, TextChangedEventArgs e)
    {
        if (History != null) FilterHistory();
    }

    void RecentKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenRecent(sender, e);
    }

    void OpenRecent(object sender, RoutedEventArgs e)
    {
        if (Recent.SelectedItem is not Meeting selected || !CanNavigate()) return;
        FilterState.SelectedIndex=0;
        FilterDate.SelectedDate=null;
        Search.Clear();
        History.SelectedItem = selected;
        OpenMeeting(sender, e);
    }

    Meeting Latest(Meeting selected) => current?.Id == selected.Id ? current : selected;

    bool FlushDocument()
    {
        try { SaveTranscript(); return true; }
        catch (Exception ex) { Error(ex); return false; }
    }

    void Edited(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || current is not Meeting meeting) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (current != meeting || !CanNavigate()) return;
            try { Store.Save(meeting); Report("Corrections enregistrées"); }
            catch (Exception ex) { Error(ex); }
        });
    }

    void Restore(object sender, RoutedEventArgs e)
    {
        if (!CanNavigate() || current == null || !FlushDocument()) return;
        try
        {
            string path = Path.Combine(current.Directory, "previous.json");
            var prior = Store.Read<Meeting>(path);
            if (prior == null || prior.Id != current.Id) { Report("Aucune version précédente."); return; }
            if (MessageBox.Show(this, "Échanger cette transcription avec la précédente ?", "Versions",
                MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            prior.Directory = current.Directory;
            Store.Write(Path.Combine(current.Directory, "restore-backup.json"), prior);
            Store.Write(path, current);
            Store.Save(prior);
            current = prior;
            Transcript.ItemsSource = prior.Segments;
            LoadHistory();
        }
        catch (Exception ex) { Error(ex); }
    }

    void Enqueue(IEnumerable<string> files)
    {
        if (processing) return;
        try
        {
            foreach (string file in files.Where(File.Exists))
                if (!queue.Contains(file, StringComparer.OrdinalIgnoreCase)) queue.Add(file);
            Store.Write(queueFile, queue);
        }
        catch (Exception ex) { Error(ex); }
    }

    void DropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Enqueue(files);
    }

    void AddFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Audio et vidéo|*.wav;*.mp3;*.m4a;*.mp4;*.mkv;*.flac;*.webm" };
        if (dialog.ShowDialog(this) == true) Enqueue(dialog.FileNames);
    }

    void RemoveFile(object sender, RoutedEventArgs e)
    {
        if (processing || Jobs.SelectedIndex < 0) return;
        queue.RemoveAt(Jobs.SelectedIndex);
        Enqueue([]);
    }

    async Task<int> AudioStream(string file,CancellationToken ct)
    {
        var probe = new ProcessStartInfo("ffprobe.exe")
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true
        };
        foreach(var arg in new[]{"-v","error","-protocol_whitelist","file","-select_streams","a",
            "-show_entries","stream=index:stream_tags=language,title","-of","csv=p=0",file})
            probe.ArgumentList.Add(arg);
        using var process=Process.Start(probe) ?? throw new IOException("FFprobe indisponible.");
        using var cancel=ct.Register(()=>{try{process.Kill(true);}catch(InvalidOperationException){}});
        string details=await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var tracks=details.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(process.ExitCode!=0 || tracks.Length==0) throw new IOException("Aucune piste audio lisible.");
        if(tracks.Length==1)return 0;
        var dialog=new Window {Owner=this, Title="Choix de la piste · "+Path.GetFileName(file),
            Width=550, SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var options=new ComboBox{ItemsSource=tracks,SelectedIndex=0};
        var confirm=new Button{Content="Importer cette piste"};
        confirm.Click+=(_,_)=>dialog.DialogResult=true;
        var panel=new StackPanel{Margin=new Thickness(20)};
        panel.Children.Add(options);
        panel.Children.Add(confirm);
        dialog.Content=panel;
        if(dialog.ShowDialog()!=true)throw new OperationCanceledException();
        return options.SelectedIndex;
    }

    async void ProcessQueue(object sender, RoutedEventArgs e)
    {
        if (!CanNavigate() || processing || !FlushDocument()) return;
        processing = true;
        try
        {
            StopMonitor();
            StopAudio();
            CaptureSettings();
            foreach (string file in queue.ToArray())
            {
                work = new CancellationTokenSource();
                SetBusy(true);
                var meeting = new Meeting { Title = Path.GetFileNameWithoutExtension(file), State = "À transcrire" };
                meeting.Directory = Path.Combine(settings.Storage, "Import_" + meeting.Id);
                string wav = Path.Combine(meeting.Directory, "pc.wav");
                try
                {
                    if (!File.Exists(file)) throw new IOException("Fichier introuvable.");
                    Directory.CreateDirectory(meeting.Directory);
                    Report("Décodage · " + meeting.Title);
                    int streamIndex=await AudioStream(file,work.Token);
                    var start = new ProcessStartInfo("ffmpeg.exe") { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var arg in new[] { "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                        "-i", file, "-map", $"0:a:{streamIndex}", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav })
                        start.ArgumentList.Add(arg);
                    using var process = Process.Start(start) ?? throw new IOException("FFmpeg indisponible.");
                    try { await process.WaitForExitAsync(work.Token); }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited) process.Kill(true);
                        await process.WaitForExitAsync();
                        throw;
                    }
                    if (process.ExitCode != 0) throw new IOException("Piste absente ou format non pris en charge.");
                    using (var audio = new WaveFileReader(wav)) meeting.Duration = audio.TotalTime.TotalSeconds;
                    if (meeting.Duration <= 0) throw new IOException("Piste vide.");
                    Store.Save(meeting);
                }
                catch (Exception ex)
                {
                    if (File.Exists(wav)) File.Delete(wav);
                    if (ex is OperationCanceledException) { Report("Import annulé."); break; }
                    Error(new IOException(meeting.Title + " · " + ex.Message));
                    continue;
                }
                finally { work.Dispose(); work = null; SetBusy(false); }
                queue.Remove(file);
                Store.Write(queueFile, queue);
                current = meeting;
                Transcript.ItemsSource = meeting.Segments;
                DocumentTitle.Text = meeting.Title;
                await Analyze();
                if (meeting.State.StartsWith("Analyse annulée")) break;
            }
        }
        catch (Exception ex) { Error(ex); }
        finally { processing = false; SetBusy(false); LoadHistory(); }
    }

    void Summary(object sender, RoutedEventArgs e)
    {
        if (!CanNavigate() || current == null || !FlushDocument()) return;
        var meeting = current;
        var document = new FlowDocument { PagePadding = new Thickness(30), FontSize = 16, ColumnWidth = 900 };
        document.Blocks.Add(new Paragraph(new Bold(new Run(meeting.Title))) { FontSize = 26 });
        document.Blocks.Add(new Paragraph(new Run("Extraits locaux · suggestions à vérifier")));
        void Section(string title, IEnumerable<Segment> excerpts)
        {
            document.Blocks.Add(new Paragraph(new Bold(new Run(title))) { FontSize = 20 });
            var items = excerpts.Take(12).ToList();
            if (items.Count == 0) document.Blocks.Add(new Paragraph(new Run("Aucun extrait identifié.")));
            foreach (var line in items)
            {
                var link = new Hyperlink(new Run(line.Stamp));
                link.Click += (_, _) => { Transcript.SelectedItem = line; Transcript.ScrollIntoView(line); };
                var paragraph = new Paragraph(link);
                paragraph.Inlines.Add(new Run("   " + line.Speaker + " · " + line.Text));
                document.Blocks.Add(paragraph);
            }
        }
        var lines = meeting.Segments.Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        bool Matches(Segment s, params string[] terms) => terms.Any(t => s.Text.Contains(t, StringComparison.OrdinalIgnoreCase));
        Section("Passages clés", lines.OrderByDescending(s => s.Text.Length).Take(5).OrderBy(s => s.Start));
        Section("Décisions possibles", lines.Where(s => Matches(s,"décid","validé","retenu","on garde","accord pour")));
        Section("Actions possibles", lines.Where(s => Matches(s,"je vais","je dois","il faut","à faire","je prépare","j’envoie","je m’occupe")));
        var panel = new DockPanel();
        var print = new Button { Content = "Imprimer ou enregistrer en PDF" };
        DockPanel.SetDock(print, Dock.Top);
        panel.Children.Add(print);
        panel.Children.Add(new FlowDocumentScrollViewer { Document = document });
        print.Click += (_, _) =>
        {
            try
            {
                var dialog = new PrintDialog();
                if (dialog.ShowDialog() == true)
                    dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, meeting.Title);
            }
            catch (Exception ex) { Error(ex); }
        };
        new Window { Owner = this, Title = "Compte rendu local", Content = panel, Width = 780, Height = 650,
            WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();
    }
}
