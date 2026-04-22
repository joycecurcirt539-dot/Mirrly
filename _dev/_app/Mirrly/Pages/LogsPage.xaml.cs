using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mirrly.Models;
using System.Collections.ObjectModel;

namespace Mirrly.Pages;

public sealed partial class LogsPage : Page
{
    private readonly ObservableCollection<ErrorLogEntry> _entries = [];

    public LogsPage()
    {
        InitializeComponent();
        ErrorsListView.ItemsSource = _entries;
        Loaded += LogsPage_Loaded;
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.ErrorLog.EntryWritten += ErrorLog_EntryWritten;
        RefreshEntries();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.ErrorLog.EntryWritten -= ErrorLog_EntryWritten;
    }

    private void LogsPage_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshEntries();
    }

    private void ErrorLog_EntryWritten(object? sender, ErrorLogEntry e)
    {
        DispatcherQueue.TryEnqueue(RefreshEntries);
    }

    private void RefreshEntries()
    {
        _entries.Clear();
        foreach (var entry in App.ErrorLog.ReadEntries())
        {
            _entries.Add(entry);
        }

        LogPathTextBlock.Text = App.ErrorLog.LogPath;
        LogCountTextBlock.Text = _entries.Count == 0
            ? "Нет ошибок"
            : _entries.Count.ToString();
        LastLogTextBlock.Text = _entries.Count == 0
            ? "нет"
            : _entries[0].TimestampText;

        EmptyStateBorder.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorsListView.Visibility = _entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshEntries();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.ErrorLog.Clear();
            RefreshEntries();
            MainWindow.Instance.ShowNotification("Лог ошибок очищен.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            MainWindow.Instance.ShowNotification(
                $"Не удалось очистить лог: {ex.Message}",
                InfoBarSeverity.Error,
                ex,
                "Logs page");
        }
    }

    private void OpenLogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.ErrorLog.OpenLogFile();
        }
        catch (Exception ex)
        {
            MainWindow.Instance.ShowNotification(
                $"Не удалось открыть лог: {ex.Message}",
                InfoBarSeverity.Error,
                ex,
                "Logs page");
        }
    }
}
