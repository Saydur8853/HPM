using System.Data;
using System.Windows.Controls;
using System.Windows.Threading;
using Asoftpro.LabGateway;
using Xunit;

public class HistoryBrowsingTests
{
    [Theory]
    [InlineData(HistoryKind.Results)]
    [InlineData(HistoryKind.Messages)]
    public void QueriesScopeDeviceAndParameterizeFiltersAndPaging(HistoryKind kind)
    {
        var search = "' OR 1=1 --%_\\";
        var query = HistoryQuery.Build(kind, "BC760", new(new(search, new(2026, 1, 1), new(2026, 1, 2)), 2, 500), false);
        Assert.Contains("device_id=@device", query.Text);
        Assert.Contains("id<=@anchor", query.Text);
        Assert.Contains("received_at<@until", query.Text);
        Assert.Contains("LIMIT @take OFFSET @skip", query.Text);
        Assert.DoesNotContain(search, query.Text);
        Assert.Equal("BC760", query.Parameters["device"]);
        Assert.Equal(200L, query.Parameters["skip"]);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)query.Parameters["until"]).Kind);
        Assert.EndsWith("\\%\\_\\\\%", (string)query.Parameters["search"]);
        if (kind == HistoryKind.Results) Assert.Contains("received_at AS \"Received\" FROM results", query.Text);
    }

    [Fact] public void InvalidRangesAndPagesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new HistoryFilter("", new(2026, 2, 1), new(2026, 1, 1)).Validate());
        Assert.Throws<ArgumentException>(() => HistoryQuery.Build(HistoryKind.Results, "BC760", new(new(), -1), false));
        Assert.Throws<ArgumentException>(() => new HistoryFilter(new string('a', 201)).Validate());
    }

    [Fact] public void OlderPagesFreezeTheirAnchorAndLatestResumesLive()
    {
        var state = new HistoryBrowseState();
        Assert.True(state.Accept(new(new(), 205, 0, 205), state.Revision));
        state.Move(1);
        Assert.False(state.Live); Assert.Equal(1, state.Request.Page); Assert.Equal(205, state.Request.Anchor);
        Assert.Equal(205, state.Capture(true).Anchor);
        state.Latest();
        Assert.True(state.Live); Assert.Equal(0, state.Request.Page); Assert.Null(state.Capture(true).Anchor);
    }

    [Fact] public void FilterChangesAndPausedSelectionsRejectOldResponses()
    {
        var state = new HistoryBrowseState(); var revision = state.Revision;
        state.Filter(new("sample"));
        Assert.False(state.Accept(new(new(), 999, 0, 999), revision));
        Assert.Equal(0, state.Total); Assert.False(state.Live);
        state.SetLive(true); revision = state.Revision; state.SetLive(false);
        Assert.False(state.Accept(new(new(), 999, 0, 999), revision));
    }

    [Fact] public void RefreshRetainsRowAndDataViewIdentityAndUpdatesOnlyChangedData()
    {
        var current = HistoryTable.Update(null, Table((3, "old"), (2, "same"), (1, "removed")));
        var selected = current.Rows.Find(2L); var view = current.DefaultView;
        view.Sort = "ID ASC";
        var updated = HistoryTable.Update(current, Table((4, "new"), (3, "changed"), (2, "same")));
        Assert.Same(current, updated); Assert.Same(view, updated.DefaultView);
        Assert.Same(selected, updated.Rows.Find(2L)); Assert.Equal("ID ASC", updated.DefaultView.Sort);
        Assert.Equal("changed", updated.Rows.Find(3L)!["Value"]); Assert.Null(updated.Rows.Find(1L));
        Assert.Equal(new long[] { 4, 3, 2 }, updated.Rows.Cast<DataRow>().Select(r => (long)r["ID"]));
    }

    [Fact] public void WpfResultSelectionSurvivesManualRefreshAndPausesLiveUpdates()
    {
        OnSta(() =>
        {
            var panel = new DevicePanel(DeviceCatalog.All.Single(d => d.Id == "BC760"));
            panel.Accept(HistoryKind.Results, new(Table((3, "old"), (2, "same")), 2, 0, 3), panel.BrowseState.Revision);
            var grid = (DataGrid)panel.FindName("ResultsGrid");
            grid.SelectedItem = grid.Items[1]; var selected = grid.SelectedItem;
            Assert.False(panel.BrowseState.Live);
            panel.Accept(HistoryKind.Results, new(Table((3, "changed"), (2, "same")), 2, 0, 3), panel.BrowseState.Revision);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Assert.Same(selected, grid.SelectedItem);
        });
    }

    private static DataTable Table(params (long Id, string Value)[] rows)
    {
        var table = new DataTable(); table.Columns.Add("ID", typeof(long)); table.Columns.Add("Value");
        foreach (var row in rows) table.Rows.Add(row.Id, row.Value);
        return table;
    }
    [Fact] public void CompactHistoryKeepsTheGridBoundedWhenOneHundredRowsAreLoaded()
    {
        OnSta(() =>
        {
            var panel = new DevicePanel(DeviceCatalog.All.Single(d => d.Id == "BC760"));
            var table = Table(Enumerable.Range(1, 100).Select(i => ((long)i, "Result")).ToArray());
            panel.Accept(HistoryKind.Results, new(table, 100, 0, 100), panel.BrowseState.Revision);
            var window = new System.Windows.Window { Content = panel, Width = 700, Height = 520, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show(); window.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var grid = (DataGrid)panel.FindName("ResultsGrid");
                Assert.InRange(grid.ActualHeight, 50, 500);
            }
            finally { window.Close(); }
        });
    }

    [Fact] public void BackToGatewayClosesTheConnectionEditorWithoutSaving()
    {
        OnSta(() =>
        {
            var window = new ConnectionWindow(preview: true) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            var closed = false; window.Closed += (_, _) => closed = true;
            try
            {
                window.Show();
                ((Button)window.FindName("CancelButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Assert.True(closed);
            }
            finally { if (!closed) window.Close(); }
        });
    }
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF test timed out.");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
