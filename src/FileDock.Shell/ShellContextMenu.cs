using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FileDock.Shell.Interop;

namespace FileDock.Shell;

public sealed partial class ShellContextMenu : IShellContextMenu
{
    private const uint ExtraIdFirst = 1;
    private const uint ExtraIdLast = 0x0FFF;
    private const uint ShellIdFirst = 0x1000;
    private const uint ShellIdLast = 0x7FFF;

    public void ShowForItems(Window owner, IReadOnlyList<string> paths, Point screenPoint,
        IReadOnlyList<ShellMenuItem>? extraItems = null, bool extended = false, Func<string, bool>? onVerb = null,
        ShellMenuCuration? curation = null)
    {
        if (paths.Count == 0) return;
        var hwnd = new WindowInteropHelper(owner).Handle;
        using var session = MenuSession.CreateForItems(hwnd, paths, extraItems, extended, curation);
        Show(session, hwnd, screenPoint, onVerb);
    }

    public void ShowForFolderBackground(Window owner, string folderPath, Point screenPoint,
        IReadOnlyList<ShellMenuItem>? extraItems = null, bool extended = false, Func<string, bool>? onVerb = null,
        ShellMenuCuration? curation = null)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        using var session = MenuSession.CreateForBackground(hwnd, folderPath, extraItems, extended, curation);
        Show(session, hwnd, screenPoint, onVerb);
    }

    /// <summary>
    /// メニューの組み立てにかかった時間（段階ごと。画面には出さない）。右クリックが遅いときの調査用（--capture-ui menutime）。
    /// </summary>
    public static string MeasureBuild(Window owner, IReadOnlyList<string> paths, bool background, ShellMenuCuration? curation)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var total = System.Diagnostics.Stopwatch.StartNew();
        using var session = background
            ? MenuSession.CreateForBackground(hwnd, paths[0], null, false, curation)
            : MenuSession.CreateForItems(hwnd, paths, null, false, curation);
        var count = session.HMenu == IntPtr.Zero ? 0 : NativeMethods.GetMenuItemCount(session.HMenu);
        return $"合計 {total.ElapsedMilliseconds} ms（{string.Join("、", session.Timings.Select(t => $"{t.Name} {t.Ms:0} ms"))}）項目 {count}";
    }

    /// <summary>直前に出したメニューの組み立ての時間（遅いときにアプリがログへ書く）。</summary>
    public static string? LastBuildTimings { get; private set; }

    /// <summary>直前に出したメニューの組み立ての時間の合計（ms。「うち」の内訳は含めない）。</summary>
    public static double LastBuildMs { get; private set; }

    public void ShowLazy(Window owner, IReadOnlyList<string> paths, bool background, Point screenPoint,
        IReadOnlyList<ShellMenuItem> items, Func<string, bool>? onVerb = null, ShellMenuCuration? curation = null)
    {
        if (paths.Count == 0) return;
        var hwnd = new WindowInteropHelper(owner).Handle;
        using var session = MenuSession.CreateLazy(hwnd, paths, background, items, curation);
        Show(session, hwnd, screenPoint, onVerb);
    }

    public bool InvokeExplorerCommand(Guid clsid, IReadOnlyList<string> paths, out string? failure)
        => MenuSession.InvokeExplorerCommand(clsid, paths, out failure);

    /// <summary>直前の下準備（WarmUp）の結果（確認用。--capture-ui menulazy が出す）。</summary>
    public static string? LastWarmUp { get; private set; }

    public void WarmUp(IReadOnlyList<(string Path, bool Background)> targets, ShellMenuCuration? curation)
    {
        if (targets.Count == 0) return;
        var thread = new Thread(() =>
        {
            var results = new List<string>();
            foreach (var (path, background) in targets)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LastWarmUp = string.Join("、", results.Append($"{(background ? "背景" : "項目")} 実行中"));
                try
                {
                    var count = MenuSession.WarmUp(path, background, curation);
                    results.Add($"{(background ? "背景" : "項目")} {sw.ElapsedMilliseconds} ms {count} 項目");
                }
                catch (Exception ex)
                {
                    // 下準備なので失敗しても何もしない（メニューを出すときに改めて組み立てる）
                    results.Add($"{(background ? "背景" : "項目")} 失敗 {ex.GetType().Name}");
                }
            }
            LastWarmUp = string.Join("、", results);
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "ShellContextMenu.WarmUp",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public bool InvokeVerb(Window owner, string path, string verb)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        // 実行するためだけに組み立てる（CMF_OPTIMIZEFORINVOKE。拡張によっては項目を全部は作らないので速い）
        using var session = MenuSession.CreateForItems(hwnd, [path], null, false, optimizeForInvoke: true);
        if (session.HMenu == IntPtr.Zero || session.ContextMenu == null) return false;
        int count = NativeMethods.GetMenuItemCount(session.HMenu);
        for (int i = 0; i < count; i++)
        {
            uint id = NativeMethods.GetMenuItemID(session.HMenu, i);
            if (id == uint.MaxValue || id < ShellIdFirst || id > ShellIdLast) continue; // 区切り・サブメニュー
            uint offset = id - ShellIdFirst;
            if (!string.Equals(session.GetVerb(offset), verb, StringComparison.OrdinalIgnoreCase)) continue;
            NativeMethods.GetCursorPos(out var pt);
            session.Invoke(offset, hwnd, pt.x, pt.y);
            return true;
        }
        return false;
    }

    private static void Show(MenuSession session, IntPtr hwnd, Point screenPoint, Func<string, bool>? onVerb)
    {
        LastBuildTimings = string.Join("、", session.Timings.Select(t => $"{t.Name} {t.Ms:0} ms"));
        LastBuildMs = session.Timings.Where(t => !t.Name.StartsWith("うち", StringComparison.Ordinal)).Sum(t => t.Ms);
        if (session.HMenu == IntPtr.Zero || NativeMethods.GetMenuItemCount(session.HMenu) <= 0) return;

        int x = (int)Math.Round(screenPoint.X), y = (int)Math.Round(screenPoint.Y);
        Action? extraAction = null;

        var source = hwnd != IntPtr.Zero ? HwndSource.FromHwnd(hwnd) : null;
        HwndSourceHook hook = session.HandleMenuMessage;
        source?.AddHook(hook);
        int cmd;
        try
        {
            // 前面化しないとメニュー外クリックで閉じない（TrackPopupMenu の既知の癖）
            NativeMethods.SetForegroundWindow(hwnd);
            cmd = NativeMethods.TrackPopupMenuEx(session.HMenu, NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON, x, y, hwnd, IntPtr.Zero);
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            source?.RemoveHook(hook);
        }

        if (cmd <= 0) return;
        if (cmd < ShellIdFirst)
        {
            session.ExtraActions.TryGetValue((uint)cmd, out extraAction);
        }
        else if (cmd > ShellIdLast)
        {
            if (!session.TryInvokeDeferred((uint)cmd, hwnd, x, y)) session.TryInvokeLazyCommand((uint)cmd);
        }
        else if (session.ContextMenu != null)
        {
            uint offset = (uint)cmd - ShellIdFirst;
            var verb = session.GetVerb(offset);
            if (onVerb != null && onVerb(verb)) return;
            session.Invoke(offset, hwnd, x, y);
        }

        // メニューを閉じた後に独自項目の処理を実行する
        session.Dispose();
        extraAction?.Invoke();
    }

    /// <summary>メニュー 1 回分のネイティブ資源。テストからも組み立てだけを行えるよう internal。</summary>
    internal sealed partial class MenuSession : IDisposable
    {
        private readonly List<IntPtr> _pidls = new();
        private readonly List<IntPtr> _bitmaps = new();
        private object? _menuObject;
        private uint _dpi;
        private bool _disposed;

        public IntPtr HMenu { get; private set; }
        public IContextMenu? ContextMenu { get; private set; }
        public IContextMenu2? ContextMenu2 { get; private set; }
        public IContextMenu3? ContextMenu3 { get; private set; }
        public Dictionary<uint, Action> ExtraActions { get; } = new();
        public string? Directory { get; private set; }

        /// <summary>組み立ての段階ごとの時間（ms）。</summary>
        internal List<(string Name, double Ms)> Timings { get; } = new();

        // 整理で項目の動詞を読む（GetCommandString）のにかかった時間の合計
        private double _verbMs;

        private void Time(string name, Action action)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                action();
            }
            finally
            {
                Timings.Add((name, sw.Elapsed.TotalMilliseconds));
            }
        }

        public static MenuSession CreateForItems(IntPtr hwnd, IReadOnlyList<string> paths, IReadOnlyList<ShellMenuItem>? extraItems, bool extended,
            ShellMenuCuration? curation = null, bool optimizeForInvoke = false)
        {
            var s = new MenuSession { _optimizeForInvoke = optimizeForInvoke };
            s._dpi = hwnd != IntPtr.Zero ? NativeMethods.GetDpiForWindow(hwnd) : 0;
            try
            {
                s.Directory = SafeParent(paths[0]);
                if (curation?.HandlerRules.Count > 0) s._handlerKeys = HandlerKeysFor(paths[0]);
                s.Time("項目の取得", () => s.BindItems(hwnd, paths));
                s.BuildMenu(extraItems, extended, curation);
            }
            catch
            {
                // シェル拡張の例外では落とさない。組み立てられた範囲でメニューを出す
            }
            return s;
        }

        public static MenuSession CreateForBackground(IntPtr hwnd, string folderPath, IReadOnlyList<ShellMenuItem>? extraItems, bool extended,
            ShellMenuCuration? curation = null)
        {
            var s = new MenuSession();
            s._dpi = hwnd != IntPtr.Zero ? NativeMethods.GetDpiForWindow(hwnd) : 0;
            try
            {
                s.Directory = folderPath;
                s._background = true;
                s._handlerKeys = ["Directory\\Background"];
                s.Time("フォルダーの取得", () => s.BindBackground(hwnd, folderPath));
                s.BuildMenu(extraItems, extended, curation);
            }
            catch
            {
                // 同上
            }
            return s;
        }

        private void BindItems(IntPtr hwnd, IReadOnlyList<string> paths)
        {
            var parsed = new List<(string Path, IntPtr Pidl)>();
            foreach (var p in paths)
            {
                var pidl = NativeMethods.ParsePidl(p);
                if (pidl == IntPtr.Zero) continue;
                _pidls.Add(pidl);
                parsed.Add((p, pidl));
            }
            if (parsed.Count == 0) return;
            _itemCount = parsed.Count;

            var firstParent = SafeParent(parsed[0].Path);
            bool sameParent = parsed.All(e => string.Equals(SafeParent(e.Path), firstParent, StringComparison.OrdinalIgnoreCase));

            if (!sameParent && TryBindItemArray(parsed.Select(e => e.Pidl).ToArray())) return;

            // 同じ親（または配列からの取得に失敗したときは先頭と同じ親の項目だけ）
            var group = sameParent
                ? parsed
                : parsed.Where(e => string.Equals(SafeParent(e.Path), firstParent, StringComparison.OrdinalIgnoreCase)).ToList();
            BindSameParent(hwnd, group.Select(e => e.Pidl).ToArray());
        }

        private void BindSameParent(IntPtr hwnd, IntPtr[] absolutePidls)
        {
            var iidFolder = ComIids.IShellFolder;
            if (NativeMethods.SHBindToParent(absolutePidls[0], ref iidFolder, out var pFolder, out _) < 0 || pFolder == IntPtr.Zero) return;
            IShellFolder? folder = null;
            try
            {
                folder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
                // ILFindLastID は絶対 PIDL 内の最後の要素を指す（別途解放しない）
                var children = absolutePidls.Select(NativeMethods.ILFindLastID).ToArray();
                var iid = ComIids.IContextMenu;
                if (folder.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iid, IntPtr.Zero, out var pcm) >= 0 && pcm != IntPtr.Zero)
                    SetMenuObject(pcm);
            }
            finally
            {
                NativeMethods.ReleaseCom(folder);
                Marshal.Release(pFolder);
            }
        }

        private bool TryBindItemArray(IntPtr[] absolutePidls)
        {
            IShellItemArray? array = null;
            try
            {
                if (NativeMethods.SHCreateShellItemArrayFromIDLists((uint)absolutePidls.Length, absolutePidls, out array) < 0 || array == null) return false;
                var bhid = ComIids.BHID_SFUIObject;
                var iid = ComIids.IContextMenu;
                if (array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var pcm) < 0 || pcm == IntPtr.Zero) return false;
                SetMenuObject(pcm);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                NativeMethods.ReleaseCom(array);
            }
        }

        private void BindBackground(IntPtr hwnd, string folderPath)
        {
            var pidl = NativeMethods.ParsePidl(folderPath);
            if (pidl == IntPtr.Zero) return;
            _pidls.Add(pidl);
            var iidFolder = ComIids.IShellFolder;
            if (NativeMethods.SHBindToObject(IntPtr.Zero, pidl, IntPtr.Zero, ref iidFolder, out var pFolder) < 0 || pFolder == IntPtr.Zero) return;
            IShellFolder? folder = null;
            try
            {
                folder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
                var iid = ComIids.IContextMenu;
                if (folder.CreateViewObject(hwnd, ref iid, out var pcm) >= 0 && pcm != IntPtr.Zero)
                    SetMenuObject(pcm);
            }
            finally
            {
                NativeMethods.ReleaseCom(folder);
                Marshal.Release(pFolder);
            }
        }

        private void SetMenuObject(IntPtr pcm)
        {
            try
            {
                _menuObject = Marshal.GetObjectForIUnknown(pcm);
                ContextMenu = _menuObject as IContextMenu;
                ContextMenu2 = _menuObject as IContextMenu2;
                ContextMenu3 = _menuObject as IContextMenu3;
            }
            finally
            {
                Marshal.Release(pcm);
            }
        }

        private void BuildMenu(IReadOnlyList<ShellMenuItem>? extraItems, bool extended, ShellMenuCuration? curation)
        {
            HMenu = NativeMethods.CreatePopupMenu();
            if (HMenu == IntPtr.Zero) return;

            uint nextId = ExtraIdFirst;
            if (extraItems != null && extraItems.Count > 0)
            {
                AddExtraItems(HMenu, extraItems, ref nextId);
                if (ContextMenu != null) InsertSeparator(HMenu);
            }

            if (ContextMenu != null)
            {
                uint flags = NativeMethods.CMF_NORMAL | NativeMethods.CMF_CANRENAME | (extended ? NativeMethods.CMF_EXTENDEDVERBS : 0)
                             | (_optimizeForInvoke ? NativeMethods.CMF_OPTIMIZEFORINVOKE : 0);
                int shellStart = NativeMethods.GetMenuItemCount(HMenu);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    // 規則で後から読み込む・読み込まない拡張は、ここでは作らせない（DESIGN 4.6.2）
                    using (BlockRuledHandlers(curation, extended))
                        ContextMenu.QueryContextMenu(HMenu, (uint)shellStart, ShellIdFirst, ShellIdLast, flags);
                }
                catch
                {
                    // シェル拡張の失敗は無視し、独自項目だけでも出す
                }
                Timings.Add(("シェルの項目（拡張を含む）", sw.Elapsed.TotalMilliseconds));
                // Shift+右クリック（拡張メニュー）は整理しない（DESIGN 4.6.1）
                if (curation != null && !extended)
                {
                    var curateSw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        Curate(shellStart, curation);
                    }
                    catch
                    {
                        // 整理に失敗しても、そのときのメニューで出す
                    }
                    if (curation.Rearrange)
                    {
                        try
                        {
                            AttachDeferredHandlers(curation);
                        }
                        catch
                        {
                            // 後から読み込む拡張を出せなくても、ほかの項目は出す
                        }
                    }
                    Timings.Add(("整理", curateSw.Elapsed.TotalMilliseconds));
                    Timings.Add(("うち動詞の読み取り", _verbMs));
                }
            }
        }

        private void AddExtraItems(IntPtr menu, IReadOnlyList<ShellMenuItem> items, ref uint nextId)
        {
            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    InsertSeparator(menu);
                    continue;
                }

                var mii = new MENUITEMINFO
                {
                    cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                    fMask = NativeMethods.MIIM_STRING | NativeMethods.MIIM_STATE | NativeMethods.MIIM_FTYPE,
                    dwTypeData = item.Text,
                    fState = (item.IsChecked ? NativeMethods.MFS_CHECKED : 0) | (item.IsEnabled ? 0 : NativeMethods.MFS_DISABLED)
                             | (item.IsDefault ? MenuInterop.MFS_DEFAULT : 0),
                };

                if (item.LazyShellGroup is not null || item.LazyCommands is not null)
                {
                    // 開いたときに中身を入れるサブメニュー（DESIGN 4.6.3）。それまでは「読み込み中…」だけ
                    var sub = NativeMethods.CreatePopupMenu();
                    AppendDisabled(sub, "読み込み中…", PlaceholderId);
                    _ownPopups.Add(sub);
                    if (item.LazyShellGroup is { } group) _lazyShellPopups[sub] = group;
                    else _lazyCommandPopups[sub] = item.LazyCommands!;
                    mii.fMask |= NativeMethods.MIIM_SUBMENU;
                    mii.hSubMenu = sub;
                }
                else if (item.Children != null && item.Children.Count > 0)
                {
                    var sub = NativeMethods.CreatePopupMenu();
                    AddExtraItems(sub, item.Children, ref nextId);
                    mii.fMask |= NativeMethods.MIIM_SUBMENU;
                    mii.hSubMenu = sub; // 親メニューの DestroyMenu で一緒に破棄される
                }
                else if (nextId <= ExtraIdLast)
                {
                    mii.fMask |= NativeMethods.MIIM_ID;
                    mii.wID = nextId;
                    if (item.OnClick != null) ExtraActions[nextId] = item.OnClick;
                    nextId++;
                }

                if (item.DotColor is Color color)
                {
                    var bmp = CreateDotBitmap(color, _dpi);
                    if (bmp != IntPtr.Zero)
                    {
                        _bitmaps.Add(bmp);
                        mii.fMask |= NativeMethods.MIIM_BITMAP;
                        mii.hbmpItem = bmp;
                    }
                }

                NativeMethods.InsertMenuItem(menu, (uint)NativeMethods.GetMenuItemCount(menu), true, ref mii);
            }
        }

        private static void InsertSeparator(IntPtr menu)
        {
            var mii = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = NativeMethods.MIIM_FTYPE,
                fType = NativeMethods.MFT_SEPARATOR,
            };
            NativeMethods.InsertMenuItem(menu, (uint)NativeMethods.GetMenuItemCount(menu), true, ref mii);
        }

        /// <summary>メニューの小アイコン大の、アンチエイリアスした色の丸（32bpp 乗算済み ARGB の DIB セクション）。</summary>
        private static IntPtr CreateDotBitmap(Color color, uint dpi)
        {
            // PerMonitorV2: オーナーウィンドウのモニターの DPI に合わせる（システム DPI ではない）
            int size = dpi > 0
                ? NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXSMICON, dpi)
                : NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
            if (size <= 0) size = 16;
            var bi = BITMAPINFO.Create32(size, size);
            var hbmp = NativeMethods.CreateDIBSection(IntPtr.Zero, ref bi, NativeMethods.DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (hbmp == IntPtr.Zero || bits == IntPtr.Zero) return IntPtr.Zero;

            double radius = size * 0.3, center = size / 2.0;
            const int ss = 4; // 4x4 のスーパーサンプリング
            var pixels = new int[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int inside = 0;
                    for (int sy = 0; sy < ss; sy++)
                    {
                        for (int sx = 0; sx < ss; sx++)
                        {
                            double dx = x + (sx + 0.5) / ss - center, dy = y + (sy + 0.5) / ss - center;
                            if (dx * dx + dy * dy <= radius * radius) inside++;
                        }
                    }
                    double coverage = inside / (double)(ss * ss) * (color.A / 255.0);
                    int a = (int)Math.Round(255 * coverage);
                    int r = (int)Math.Round(color.R * coverage);
                    int g = (int)Math.Round(color.G * coverage);
                    int b = (int)Math.Round(color.B * coverage);
                    pixels[y * size + x] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            return hbmp;
        }

        /// <summary>メニュー表示中のメッセージを IContextMenu3/2 に回す（「新規作成」「送る」やオーナー描画項目に必要）。</summary>
        public IntPtr HandleMenuMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case NativeMethods.WM_INITMENUPOPUP:
                case NativeMethods.WM_DRAWITEM:
                case NativeMethods.WM_MEASUREITEM:
                case NativeMethods.WM_MENUCHAR:
                case NativeMethods.WM_MENUSELECT:
                    break;
                default:
                    return IntPtr.Zero;
            }
            // DRAWITEM/MEASUREITEM の wParam が 0 以外はコントロール由来なので対象外
            if ((msg == NativeMethods.WM_DRAWITEM || msg == NativeMethods.WM_MEASUREITEM) && wParam != IntPtr.Zero) return IntPtr.Zero;
            // 開いたときに中身を入れるサブメニュー（シェルのメニュー・IExplorerCommand）
            if (msg == NativeMethods.WM_INITMENUPOPUP && FillLazyPopup(wParam)) return IntPtr.Zero;
            // 後から読み込む拡張のサブメニュー・項目はその拡張だけに回す（開く直前にここで読み込む）
            if (RouteDeferredMessage(msg, wParam, lParam, ref handled, out var deferredResult)) return deferredResult;
            // 整理で作った自前のサブメニューはシェルの物ではないので渡さない
            if (msg == NativeMethods.WM_INITMENUPOPUP && IsOwnPopup(wParam)) return IntPtr.Zero;
            // WM_MENUCHAR / WM_MENUSELECT は lParam が対象メニュー。自前のサブメニューの位置を拡張に答えさせない
            // （拡張が自分のサブメニューの位置で MNC_EXECUTE を返し、別の項目が実行されるため。handled にせず MNC_IGNORE にする）
            if ((msg == NativeMethods.WM_MENUCHAR || msg == NativeMethods.WM_MENUSELECT) && IsOwnPopup(lParam)) return IntPtr.Zero;

            return ForwardTo(ContextMenu3, ContextMenu2, msg, wParam, lParam, ref handled);
        }

        private static IntPtr ForwardTo(IContextMenu3? menu3, IContextMenu2? menu2, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (menu3 != null)
                {
                    if (menu3.HandleMenuMsg2((uint)msg, wParam, lParam, out var result) >= 0 && msg != NativeMethods.WM_MENUSELECT)
                    {
                        handled = true;
                        return result;
                    }
                }
                else if (menu2 != null && msg != NativeMethods.WM_MENUCHAR)
                {
                    if (menu2.HandleMenuMsg((uint)msg, wParam, lParam) >= 0 && msg != NativeMethods.WM_MENUSELECT)
                    {
                        handled = true;
                        return msg == NativeMethods.WM_INITMENUPOPUP ? IntPtr.Zero : new IntPtr(1);
                    }
                }
            }
            catch
            {
                // シェル拡張の例外は無視
            }
            return IntPtr.Zero;
        }

        /// <summary>シェル項目の正規動詞。取れなければ空文字。</summary>
        public string GetVerb(uint offset)
        {
            if (ContextMenu == null) return "";
            const int cch = 512;
            var buffer = Marshal.AllocHGlobal(cch * 2);
            try
            {
                // 行儀の悪い拡張が終端しない場合に備えて 0 で埋める
                Marshal.Copy(new byte[cch * 2], 0, buffer, cch * 2);
                if (ContextMenu.GetCommandString(new UIntPtr(offset), NativeMethods.GCS_VERBW, IntPtr.Zero, buffer, cch) < 0) return "";
                return Marshal.PtrToStringUni(buffer) ?? "";
            }
            catch
            {
                return "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Invoke(uint offset, IntPtr hwnd, int x, int y)
        {
            if (ContextMenu != null) InvokeOn(ContextMenu, offset, hwnd, x, y);
        }

        private void InvokeOn(IContextMenu menu, uint offset, IntPtr hwnd, int x, int y)
        {
            IntPtr dirA = IntPtr.Zero, dirW = IntPtr.Zero;
            try
            {
                uint mask = NativeMethods.CMIC_MASK_UNICODE | NativeMethods.CMIC_MASK_PTINVOKE;
                if (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) < 0) mask |= NativeMethods.CMIC_MASK_CONTROL_DOWN;
                if (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) < 0) mask |= NativeMethods.CMIC_MASK_SHIFT_DOWN;
                if (!string.IsNullOrEmpty(Directory))
                {
                    dirA = Marshal.StringToHGlobalAnsi(Directory);
                    dirW = Marshal.StringToHGlobalUni(Directory);
                }
                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    fMask = mask,
                    hwnd = hwnd,
                    lpVerb = new IntPtr(offset), // MAKEINTRESOURCE
                    lpVerbW = new IntPtr(offset),
                    lpDirectory = dirA,
                    lpDirectoryW = dirW,
                    nShow = NativeMethods.SW_SHOWNORMAL,
                    ptInvoke = new POINT { x = x, y = y },
                };
                menu.InvokeCommand(ref info);
            }
            catch
            {
                // シェル拡張の例外では落とさない
            }
            finally
            {
                if (dirA != IntPtr.Zero) Marshal.FreeHGlobal(dirA);
                if (dirW != IntPtr.Zero) Marshal.FreeHGlobal(dirW);
            }
        }

        private static string? SafeParent(string path)
        {
            try
            {
                return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (HMenu != IntPtr.Zero)
            {
                NativeMethods.DestroyMenu(HMenu);
                HMenu = IntPtr.Zero;
            }
            DestroyDetachedMenus();
            DisposeDeferred();
            DisposeLazy();
            foreach (var b in _bitmaps) NativeMethods.DeleteObject(b);
            _bitmaps.Clear();
            ContextMenu = null;
            ContextMenu2 = null;
            ContextMenu3 = null;
            NativeMethods.ReleaseCom(_menuObject);
            _menuObject = null;
            foreach (var p in _pidls) NativeMethods.ILFree(p);
            _pidls.Clear();
        }
    }
}
