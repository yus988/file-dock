using System.Collections.Specialized;
using System.IO;
using System.Windows.Threading;
using FileDock.App.Services;
using FileDock.App.ViewModels;
using FileDock.App.Views;

namespace FileDock.App.Tests;

public class NameColumnFitTests
{
    [Theory]
    // 十分に広い: 保存した幅のまま（それより広げない）
    [InlineData(340, 2000, 518, 340)]
    // 狭い: ほかの列が見えるように縮める（表示幅 − 行の枠 4 − ほかの列）
    [InlineData(340, 773, 518, 251)]
    // さらに狭い: 最小幅 160 で止める（収まらない分は横のスクロールバー）
    [InlineData(340, 500, 518, 160)]
    // 保存した幅が最小幅より狭ければ、保存した幅のまま
    [InlineData(120, 500, 518, 120)]
    // 端数は切り捨てて、横のスクロールバーを出さない
    [InlineData(340, 773.6, 518, 251)]
    public void Width(double saved, double viewport, double others, double expected)
        => Assert.Equal(expected, NameColumnFit.Width(saved, viewport, others));

    [Theory]
    // 収まる幅（表示幅 − 行の枠 4 − ほかの列 = 251）まではみ出さない
    [InlineData(251, 773, 518, false)]
    [InlineData(252, 773, 518, true)]
    // 狭いペインでは最小幅 160 までは縮める対象にしない
    [InlineData(160, 500, 518, false)]
    [InlineData(600, 500, 518, true)]
    public void Overflows(double width, double viewport, double others, bool expected)
        => Assert.Equal(expected, NameColumnFit.Overflows(width, viewport, others));
}

public class SizeCellFormatTests
{
    // 1 文字 7px の等幅とみなして測る
    private static double Measure(string text) => text.Length * 7;

    [Fact]
    public void Wide_UsesKilobytes()
        => Assert.Equal("120,564 KB", SizeCell.Choose(123456789, 200, Measure));

    [Fact]
    public void Narrow_UsesShortForm()
    {
        // "120,564 KB" は 70px、"117 MB" は 42px
        Assert.Equal("117 MB", SizeCell.Choose(123456789, 69, Measure));
        Assert.Equal("117 MB", SizeCell.Choose(123456789, 42, Measure));
    }

    [Fact]
    public void TooNarrow_ShowsEllipsis_NeverPartOfNumber()
        => Assert.Equal("…", SizeCell.Choose(123456789, 41, Measure));

    [Fact]
    public void Null_IsBlank()
        => Assert.Equal(string.Empty, SizeCell.Choose(null, 200, Measure));

    [Fact]
    public void ExactFit_UsesLongerForm()
        => Assert.Equal("1 KB", SizeCell.Choose(812, 28, Measure));
}

/// <summary>並べ替えは 1 回の Reset で反映し、設定（SettingsChanged）にも他のタブにも触れない。</summary>
public sealed class FolderSortTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileDockTests", Guid.NewGuid().ToString("N"));
    private readonly string _folder;

    public FolderSortTests()
    {
        _folder = Path.Combine(_root, "items");
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(Path.Combine(_folder, "sub"));
        for (var i = 0; i < 300; i++)
            File.WriteAllBytes(Path.Combine(_folder, $"f{i:D3}{(i % 3 == 0 ? ".txt" : ".bin")}"), new byte[(i * 37) % 1000]);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>STA のスレッドで Dispatcher を回しながら非同期の本体を実行する。</summary>
    private static void RunOnDispatcher(Func<Task> body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException("STA のテストが失敗: " + failure);
    }

    private void WithFolder(Func<AppServices, FolderViewModel, FolderViewModel, Task> body) => RunOnDispatcher(async () =>
    {
        using var services = AppServices.Create(Dispatcher.CurrentDispatcher, Path.Combine(_root, "data"), isCaptureMode: true);
        using var vm = new FolderViewModel(services);
        using var other = new FolderViewModel(services);
        await vm.NavigateTo(_folder);
        await other.NavigateTo(_folder);
        await body(services, vm, other);
    });

    [Fact]
    public void SetSort_RaisesOneReset_AndNoSettingsChanged()
        => WithFolder(async (services, vm, other) =>
        {
            var settingsChanged = 0;
            services.SettingsChanged += (_, _) => settingsChanged++;
            var events = new List<NotifyCollectionChangedAction>();
            vm.Items.CollectionChanged += (_, e) => events.Add(e.Action);
            var otherEvents = 0;
            other.Items.CollectionChanged += (_, _) => otherEvents++;

            vm.SetSort(SortColumn.Size, descending: true);
            Assert.Equal(SortColumn.Size, vm.SortColumn);
            await vm.WhenSorted;

            Assert.Equal([NotifyCollectionChangedAction.Reset], events);
            Assert.Equal(0, settingsChanged);
            Assert.Equal(0, otherEvents);
            // フォルダーとファイルを分けずにサイズの降順
            var sizes = vm.Items.Select(i => i.Size).ToList();
            Assert.Equal(sizes.OrderByDescending(s => s), sizes);
            Assert.Equal(301, vm.Items.Count);
        });

    [Fact]
    public void RapidSorts_ApplyOnlyTheLatest()
        => WithFolder(async (_, vm, _) =>
        {
            var resets = 0;
            vm.Items.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            vm.SetSort(SortColumn.Size, descending: false);
            vm.SetSort(SortColumn.Type, descending: true);
            await vm.WhenSorted;

            Assert.Equal(1, resets);
            Assert.Equal(SortColumn.Type, vm.SortColumn);
            var expected = new ItemComparer(SortColumn.Type, true).SortCopy(vm.Items.ToList());
            Assert.Equal(expected, vm.Items);
        });

    /// <summary>日時・サイズの列は最初のクリックで降順、名前などは昇順。同じ列をもう一度押すと逆（DESIGN 4.3）。</summary>
    [Fact]
    public void FirstClick_DateAndSizeDescending_NameAscending()
        => WithFolder(async (_, vm, _) =>
        {
            vm.SortBy(SortColumn.Date);
            await vm.WhenSorted;
            Assert.True(vm.SortDescending);
            vm.SortBy(SortColumn.Date);
            await vm.WhenSorted;
            Assert.False(vm.SortDescending);

            vm.SortBy(SortColumn.Size);
            await vm.WhenSorted;
            Assert.True(vm.SortDescending);

            vm.SortBy(SortColumn.Name);
            await vm.WhenSorted;
            Assert.False(vm.SortDescending);
            vm.SortBy(SortColumn.Type);
            await vm.WhenSorted;
            Assert.False(vm.SortDescending);
        });

    /// <summary>ユーザーの並べ替え（見出し・メニュー）の Reset だけが先頭へのスクロールを求める（DESIGN 4.3）。</summary>
    [Fact]
    public void UserSort_AsksViewToScrollToTop_OthersKeepPosition()
        => WithFolder(async (_, vm, _) =>
        {
            var resets = new List<bool>();
            vm.VisibleItemsReset += (_, e) => resets.Add(e.ScrollToTop);

            vm.SortBy(SortColumn.Date);
            await vm.WhenSorted;
            Assert.Equal([true], resets);

            // 復元・列を隠したときの戻しなど（userRequest なし）はスクロール位置を保つ
            vm.SetSort(SortColumn.Size, descending: false);
            await vm.WhenSorted;
            Assert.Equal([true, false], resets);

            vm.SetSort(SortColumn.Name, descending: true, userRequest: true);
            await vm.WhenSorted;
            // 反映した後の絞り込みの作り直しは先頭へ戻さない
            vm.FilterText = "f1";
            vm.FilterText = string.Empty;
            Assert.True(resets[2]);
            Assert.DoesNotContain(true, resets.Skip(3));
        });
}
