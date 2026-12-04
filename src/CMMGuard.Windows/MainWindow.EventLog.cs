using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CMMGuard.Core;
using Microsoft.Win32;

namespace CMMGuard.Windows;

public partial class MainWindow
{
    private readonly ObservableCollection<LogEvent> visibleLog = [];
    private EventLog log = null!;
    private string? logActionNotice;

    private void AttachLog()
    {
        log = new EventLog(() => local?.PathFor("logs") ??
            throw new UnauthorizedAccessException("Protected program data is unavailable."));
        EventList.ItemsSource = visibleLog;
        SeverityFilter.ItemsSource = Enum.GetValues<Severity>();
        SeverityFilter.SelectedItem = Severity.Info;
        log.Added += AppendEvent;
        // Handle a storage error occurring before the listener was attached.
        foreach (var existing in log.Snapshot())
            AddVisible(existing);
        UpdateLogNotice();
    }

    private void AppendEvent(LogEvent entry) => _ = Dispatcher.BeginInvoke(() => AddVisible(entry));

    private void AddVisible(LogEvent entry)
    {
        var scroll = FindScrollViewer(EventList);
        var follow = scroll is null || scroll.ScrollableHeight - scroll.VerticalOffset < 1;
        if (!visibleLog.Contains(entry))
        {
            visibleLog.Add(entry);
            if (visibleLog.Count > 1000)
                visibleLog.RemoveAt(0);
        }
        UpdateLogNotice();
        if (follow && EventList.Items.Count > 0)
            EventList.ScrollIntoView(EventList.Items[^1]);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject node)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            var child = VisualTreeHelper.GetChild(node, index);
            if (child is ScrollViewer scroll)
                return scroll;
            if (FindScrollViewer(child) is { } nested)
                return nested;
        }
        return null;
    }

    private void RefreshLogFilter(object sender, SelectionChangedEventArgs args)
    {
        if (EventList.ItemsSource is null)
            return;
        var minimum = SeverityFilter.SelectedItem is Severity value ? value : Severity.Info;
        CollectionViewSource.GetDefaultView(visibleLog).Filter = item =>
            item is LogEvent entry && entry.Level >= minimum;
    }

    private void ClearLogView(object sender, RoutedEventArgs args)
    {
        visibleLog.Clear();
        logActionNotice = "View cleared. Saved logs and recovery data are intact.";
        UpdateLogNotice();
    }

    private void CopyLog(object sender, RoutedEventArgs args)
    {
        try
        {
            var text = RenderLog();
            if (text.Length > 0)
                Clipboard.SetText(text);
            logActionNotice = text.Length == 0 ? "No events to copy." : "Log copied.";
            UpdateLogNotice();
        }
        catch (Exception ex) { LogActionFailed("CopyFailed", "Could not copy the log.", ex); }
    }

    private async void ExportLog(object sender, RoutedEventArgs args)
    {
        try
        {
            var dialog = new SaveFileDialog { Filter = "Text log (*.log)|*.log", FileName = "cmmguard-diagnostics.log" };
            if (dialog.ShowDialog(this) != true)
                return;
            var root = Path.GetPathRoot(dialog.FileName);
            if (root is null || new DriveInfo(root).DriveType is DriveType.Network or DriveType.Unknown)
                throw new IOException("Choose a local drive for the export.");
            // CreateNew avoids overwriting an existing log, journal, or other privileged file.
            var content = RenderLog();
            using var stream = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);
            await writer.WriteAsync(content);
            logActionNotice = "Log exported.";
            UpdateLogNotice();
            log.Record(Severity.Info, "Logging", "Exported", "An event log was exported.");
        }
        catch (Exception ex) { LogActionFailed("ExportFailed", "Could not export the log. Choose a new local filename.", ex); }
    }

    private string RenderLog() => EventLog.Render(EventList.Items.Cast<LogEvent>(), IncludeDetails.IsChecked != true);

    private void LogActionFailed(string step, string message, Exception error)
    {
        logActionNotice = message;
        UpdateLogNotice();
        log.Record(Severity.Error, "Logging", step, message, error: error);
    }

    private void UpdateLogNotice() => LogNotice.Text = string.Join(" ",
        new[] { log?.StorageError, logActionNotice }.Where(value => value is not null));
}
