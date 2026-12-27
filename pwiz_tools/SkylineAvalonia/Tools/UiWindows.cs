/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using pwiz.SkylineAvalonia.Graphs;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkylineTool;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// The windows and panels of Avalonia Skyline as <see cref="IUiWindow"/>s, and what a user's gesture on
/// them does: it runs on the UI thread, then what it started is let settle, and a window it opened is
/// named in its result for the caller to drive next. Callable from any thread.
/// </summary>
internal sealed class UiWindows
{
    // How long a dismissed dialog may take to close, as one that saves on OK does
    private const int DISMISS_TIMEOUT_MILLIS = 30000;
    // How long a grid verb waits for a report to run, and how often it looks
    private const int REPORT_TIMEOUT_MILLIS = 30000;
    private const int REPORT_POLL_MILLIS = 100;
    // How long an opened menu may take to show its items, and the least width of one that does
    private const int MENU_TIMEOUT_MILLIS = 5000;
    private const double MIN_MENU_WIDTH = 20;
    public const string MESSAGE_SKYLINE_CLOSED = @"Skyline closed.";

    private readonly MainWindow _mainWindow;

    public UiWindows(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    /// <summary>How long to give the UI thread to answer before giving up. One that is free does it at once.</summary>
    public int UiThreadTimeoutMillis { get; set; } = 2000;

    public IUiWindow MainWindow => new AvaloniaUiWindow(this, OnUiThread(() => new OpenForms(_mainWindow).DescribeWindow(_mainWindow).Id));

    public IList<IUiWindow> OpenWindows =>
        OnUiThread(() => new OpenForms(_mainWindow).GetForms())
            .Select(form => (IUiWindow)new AvaloniaUiWindow(this, form.Id, form)).ToList();

    public IUiWindow GetWindow(string formId) => new AvaloniaUiWindow(this, formId);

    public ActionResult ClickMainMenuItem(string menuPath)
    {
        return Gesture(() => new MenuClicker(_mainWindow.MainMenu, @"the menu bar").Click(menuPath));
    }

    /// <summary>
    /// The form as a PNG image, drawn from Skyline's own controls rather than copied from the screen, so nothing
    /// covering it shows and no other application is captured: at the size it shows at, or laid out at
    /// <paramref name="layoutSize"/> for the image alone and then laid out again where it shows. UI thread only.
    /// </summary>
    public byte[] FormPng(string formId, Size? layoutSize = null)
    {
        var form = new OpenForms(_mainWindow).FindForm(formId)
                   ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
        var size = layoutSize ?? form.Bounds.Size;
        // A dock tab behind another is taken out of its window, where it draws with no theme and no rows
        if (!form.IsEffectivelyVisible || TopLevel.GetTopLevel(form) == null || size.Width < 1 || size.Height < 1)
            throw new ArgumentException(@"The form " + formId + @" is not shown, as when it is behind another tab. Show it first.");
        double scale = TopLevel.GetTopLevel(form)?.RenderScaling ?? 1;
        var pixelSize = new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96 * scale, 96 * scale));
        // Subpixel text needs an opaque background, which a bitmap of one panel lacks, so it is drawn
        // unsmoothed unless the panel asks for plain smoothing while it is drawn
        var textRenderingMode = TextOptions.GetTextRenderingMode(form);
        TextOptions.SetTextRenderingMode(form, TextRenderingMode.Antialias);
        var bounds = form.Bounds;
        // Rows a grid would make only once they scroll into the window are made for an image taller than the form
        var allRows = layoutSize == null || size.Height <= bounds.Height
            ? new List<IDisposable>()
            : form.GetSelfAndVisualDescendants().OfType<IRealizeAllRows>().Select(grid => grid.RealizeAllRows()).ToList();
        try
        {
            if (layoutSize != null)
            {
                LayOut(form, new Rect(bounds.Position, size));
                // At another size, what the user last acted on in a tree or grid may be out of sight
                foreach (var scrolled in form.GetSelfAndVisualDescendants().OfType<IScrollToCurrent>())
                    scrolled.ScrollToCurrent();
                // A graph sizes its legend from the layout of its last rendering, which was at the size it shows
                // at, so it is rendered once at the new size before the rendering kept
                bitmap.Render(form);
                LayOut(form, new Rect(bounds.Position, size));
            }
            bitmap.Render(form);
        }
        finally
        {
            TextOptions.SetTextRenderingMode(form, textRenderingMode);
            foreach (var rows in allRows)
                rows.Dispose();
            if (layoutSize != null)
            {
                form.Measure(bounds.Size);
                form.Arrange(bounds);
                form.InvalidateMeasure();
            }
        }
        // A panel draws nothing where its window's background shows through, as beside the buttons over a graph
        using var opaque = new RenderTargetBitmap(pixelSize, new Vector(96 * scale, 96 * scale));
        using (var context = opaque.CreateDrawingContext())
        {
            var rect = new Rect(bitmap.Size);
            context.FillRectangle((TopLevel.GetTopLevel(form) as Window)?.Background ?? Brushes.White, rect);
            context.DrawImage(bitmap, rect);
        }
        using var stream = new MemoryStream();
        opaque.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    /// <summary>One control of a form as a PNG image, at the size it shows at. UI thread only.</summary>
    public byte[] ControlPng(string formId, string controlId)
    {
        var control = Controls(formId).Find(controlId, _ => true, @"control");
        var size = control.Bounds.Size;
        if (!control.IsEffectivelyVisible || size.Width < 1 || size.Height < 1)
            throw new ArgumentException(@"The control " + controlId + @" of the form " + formId + @" is not shown.");
        return ControlPng(control, size);
    }

    /// <summary>The image of a data tip, laid out over the main window for as long as it takes. UI thread only.</summary>
    public byte[] TipPng(Control tip)
    {
        var layer = OverlayLayer.GetOverlayLayer(_mainWindow) ?? throw new InvalidOperationException(@"The main window has no overlay.");
        var border = new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Padding = new Thickness(8), Child = tip,
        };
        layer.Children.Add(border);
        try
        {
            layer.UpdateLayout();
            return ControlPng(border, border.Bounds.Size);
        }
        finally
        {
            layer.Children.Remove(border);
        }
    }

    private static byte[] ControlPng(Control control, Size size)
    {
        double scale = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
            new Vector(96 * scale, 96 * scale));
        var textRenderingMode = TextOptions.GetTextRenderingMode(control);
        TextOptions.SetTextRenderingMode(control, TextRenderingMode.Antialias);
        try
        {
            bitmap.Render(control);
        }
        finally
        {
            TextOptions.SetTextRenderingMode(control, textRenderingMode);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    /// <summary>
    /// As <see cref="FormPng"/>, with what the form's open menus show drawn over the form where each shows, in
    /// the order given. The image is as large as the form and the menus together need. UI thread only.
    /// </summary>
    public byte[] FormPngWithPopups(string formId, IReadOnlyList<Control> popupContents, Size? layoutSize = null)
    {
        var form = new OpenForms(_mainWindow).FindForm(formId)
                   ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
        double scale = TopLevel.GetTopLevel(form)?.RenderScaling ?? 1;
        var formOrigin = form.PointToScreen(new Point(0, 0));
        // Each menu's place over the form, in the pixels of the image
        var popups = new List<(RenderTargetBitmap Image, PixelRect Rect)>();
        try
        {
            // The menus first: laying the form out for its image may remake the grid cell a list drops from
            foreach (var content in popupContents)
            {
                var size = content.Bounds.Size;
                if (!content.IsEffectivelyVisible || size.Width < 1 || size.Height < 1)
                    throw new InvalidOperationException(@"A menu of the form " + formId + @" did not open.");
                double popupScale = TopLevel.GetTopLevel(content)?.RenderScaling ?? scale;
                var pixelSize = new PixelSize((int)Math.Ceiling(size.Width * popupScale), (int)Math.Ceiling(size.Height * popupScale));
                var image = new RenderTargetBitmap(pixelSize, new Vector(96 * popupScale, 96 * popupScale));
                var textRenderingMode = TextOptions.GetTextRenderingMode(content);
                TextOptions.SetTextRenderingMode(content, TextRenderingMode.Antialias);
                try
                {
                    image.Render(content);
                }
                finally
                {
                    TextOptions.SetTextRenderingMode(content, textRenderingMode);
                }
                var origin = content.PointToScreen(new Point(0, 0));
                var rect = new PixelRect(origin.X - formOrigin.X, origin.Y - formOrigin.Y, pixelSize.Width, pixelSize.Height);
                popups.Add((image, rect));
            }
            using var formImage = new Bitmap(new MemoryStream(FormPng(formId, layoutSize)));
            var union = new PixelRect(0, 0, formImage.PixelSize.Width, formImage.PixelSize.Height);
            foreach (var (_, rect) in popups)
                union = union.Union(rect);
            using var bitmap = new RenderTargetBitmap(union.Size, new Vector(96, 96));
            using (var context = bitmap.CreateDrawingContext())
            {
                context.DrawImage(formImage, new Rect(-union.X, -union.Y, formImage.PixelSize.Width, formImage.PixelSize.Height));
                foreach (var (image, rect) in popups)
                    context.DrawImage(image, new Rect(rect.X - union.X, rect.Y - union.Y, rect.Width, rect.Height));
            }
            using var stream = new MemoryStream();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }
        finally
        {
            foreach (var (image, _) in popups)
                image.Dispose();
        }
    }

    /// <summary>
    /// Lays a form out at a size other than the one it shows at. The pass that follows lets the form's controls
    /// settle, but a form whose wanted size changed has its parent lay it out again, at the size it shows at,
    /// so it is measured and arranged once more after.
    /// </summary>
    private static void LayOut(Control form, Rect rect)
    {
        form.Measure(rect.Size);
        form.Arrange(rect);
        form.UpdateLayout();
        form.Measure(rect.Size);
        form.Arrange(rect);
    }

    /// <summary>
    /// Runs a function on the UI thread and returns its result, or throws if the UI thread is too busy to
    /// run it in time or Skyline has closed.
    /// </summary>
    public T OnUiThread<T>(Func<T> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return func();
        var task = Dispatcher.UIThread.InvokeAsync(func).GetTask();
        // WaitAny, unlike Wait, does not throw when the function did, and GetResult throws what it threw
        // rather than an AggregateException around it
        if (Task.WaitAny(new Task[] { task, _mainWindow.ClosedTask }, UiThreadTimeoutMillis) < 0)
        {
            throw new TimeoutException(LlmInstruction.SpaceSeparate(@"Skyline's user interface is busy and did",
                @"not answer in time. Try again."));
        }
        if (!task.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Does a user's gesture on the UI thread and lets what it starts settle. A window it opened is the dialog
    /// the result names, for the caller to drive next.
    /// </summary>
    public ActionResult Gesture(Action gesture)
    {
        var before = OnUiThread(() =>
        {
            var windows = new OpenForms(_mainWindow).Windows;
            gesture();
            return windows;
        });
        try
        {
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindow.ClosedTask.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    /// <summary>Closes a dialog with one of its buttons, and waits until it has closed.</summary>
    private ActionResult Dismiss(string formId, Action<FormControls> dismiss)
    {
        var (window, before) = OnUiThread(() =>
        {
            var dialog = FindDialog(formId);
            var windows = new OpenForms(_mainWindow).Windows;
            dismiss(Controls(formId));
            return (dialog, windows);
        });
        var stopwatch = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                WaitForUiIdle();
                if (!OnUiThread(() => window.IsVisible))
                    break;
                // A dialog that stays open to show a window, as one does to say what is wrong with its
                // values, leaves that window for the caller to answer
                var opened = OnUiThread(() => ResultAfter(before));
                if (!opened.Completed)
                    return opened;
                if (stopwatch.ElapsedMilliseconds > DISMISS_TIMEOUT_MILLIS)
                {
                    return new ActionResult
                    {
                        Completed = false, FormId = formId,
                        Message = LlmInstruction.SpaceSeparate(@"The dialog did not close. It says:",
                            OnUiThread(() => FormControls.WindowText(window))),
                    };
                }
            }
            // A dialog that closes Skyline, as its save-changes prompt does, closes the main window next
            WaitForUiIdle();
            return OnUiThread(() => ResultAfter(before));
        }
        catch (InvalidOperationException) when (_mainWindow.ClosedTask.IsCompleted)
        {
            return new ActionResult { Completed = true, Message = MESSAGE_SKYLINE_CLOSED };
        }
    }

    private void WaitForUiIdle()
    {
        // Twice, because a window the gesture opens is shown in a pass after the one that ran the gesture
        for (int i = 0; i < 2; i++)
        {
            var idle = Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).GetTask();
            Task.WaitAny(new[] { idle, _mainWindow.ClosedTask }, UiThreadTimeoutMillis);
        }
        if (_mainWindow.ClosedTask.IsCompleted)
            throw new InvalidOperationException(MESSAGE_SKYLINE_CLOSED);
    }

    // UI thread only
    private ActionResult ResultAfter(IReadOnlyList<Window> before)
    {
        var openForms = new OpenForms(_mainWindow);
        var opened = openForms.Windows.FirstOrDefault(window => !before.Contains(window));
        if (opened == null)
            return new ActionResult { Completed = true };
        var form = openForms.DescribeWindow(opened);
        return new ActionResult { Completed = false, FormId = form.Id, Message = form.DetailedMessage ?? form.Title };
    }

    // UI thread only
    private FormControls Controls(string formId)
    {
        return new FormControls(formId, FindFormControl(formId));
    }

    // UI thread only
    private Control FindFormControl(string formId)
    {
        return new OpenForms(_mainWindow).FindForm(formId)
               ?? throw new ArgumentException(@"No open form has the id " + formId + @". Call get_open_forms for the ids of the open forms.");
    }

    // UI thread only
    private Window FindDialog(string formId)
    {
        return FindFormControl(formId) as Window
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"is a panel of the main window, not a dialog, so it cannot be dismissed."));
    }

    /// <summary>The report grid of a form, once the report it is running, if any, shows its rows.</summary>
    private ReportGridView WaitForReport(string formId)
    {
        var grid = OnUiThread(() => FindReportGrid(formId));
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            // A change the caller just made starts the report again in the UI thread's next pass
            WaitForUiIdle();
            if (!OnUiThread(() => grid.IsRunning))
                return grid;
            if (stopwatch.ElapsedMilliseconds > REPORT_TIMEOUT_MILLIS)
                throw new TimeoutException(@"The report in " + formId + @" is still running. Try again.");
            Thread.Sleep(REPORT_POLL_MILLIS);
        }
    }

    // UI thread only
    private ReportGridView FindReportGrid(string formId)
    {
        return TryFindReportGrid(formId)
               ?? throw new ArgumentException(LlmInstruction.SpaceSeparate(@"The form", formId,
                   @"has no grid. Open one from View > Live Reports, such as the Document Grid."));
    }

    // UI thread only
    private ReportGridView? TryFindReportGrid(string formId)
    {
        var form = FindFormControl(formId);
        return form as ReportGridView ?? form.GetLogicalDescendants().OfType<ReportGridView>().FirstOrDefault();
    }

    /// <summary>
    /// The grid a user types into in a dialog, as the List Designer's, or null when the form has none. A grid on
    /// a tab that is not showing is passed over. In a dialog with several, as Edit iRT Calculator's, the one named
    /// <paramref name="gridId"/>, as the WinForms connector finds a grid by its name; else the first.
    /// </summary>
    // UI thread only
    private EditableGrid? FindEditableGrid(string formId, string? gridId)
    {
        var form = FindFormControl(formId);
        if (form is EditableGrid formGrid)
            return formGrid;
        var grids = form.GetLogicalDescendants().OfType<EditableGrid>().Where(grid =>
            !grid.GetLogicalAncestors().Any(ancestor => ancestor is TabItem { IsSelected: false })).ToList();
        return NamedOrFirst(grids, gridId);
    }

    /// <summary>The read-only grid of a dialog that has no grid to type into, as the Rule Editor's preview, or null.</summary>
    // UI thread only
    private TextGrid? FindTextGrid(string formId, string? gridId)
    {
        return NamedOrFirst(FindFormControl(formId).GetLogicalDescendants().OfType<TextGrid>().ToList(), gridId);
    }

    private static TGrid? NamedOrFirst<TGrid>(IList<TGrid> grids, string? gridId) where TGrid : Control
    {
        return grids.FirstOrDefault(grid => gridId != null && string.Equals(grid.Name, gridId, StringComparison.OrdinalIgnoreCase))
               ?? grids.FirstOrDefault();
    }

    /// <summary>A window or panel, found by its form id each time it is acted on.</summary>
    private sealed class AvaloniaUiWindow : IUiWindow
    {
        private readonly UiWindows _windows;
        // What the window was when it was listed, if it was
        private readonly FormInfo? _listed;

        public AvaloniaUiWindow(UiWindows windows, string formId, FormInfo? listed = null)
        {
            _windows = windows;
            FormId = formId;
            _listed = listed;
        }

        public string FormId { get; }

        public FormInfo GetFormInfo()
        {
            return _listed ?? _windows.OnUiThread(() => new OpenForms(_windows._mainWindow).GetForms().FirstOrDefault(form => form.Id == FormId))
                   ?? throw new ArgumentException(@"No open form has the id " + FormId + @". Call get_open_forms for the ids of the open forms.");
        }

        public ControlInfo[] GetControls()
        {
            return _windows.OnUiThread(() => _windows.Controls(FormId).Describe());
        }

        public byte[] GetImage()
        {
            return Image(null);
        }

        public byte[] GetImage(int width, int height)
        {
            return Image(new Size(width, height));
        }

        // The form with the lists of its open drop-downs over it, as a cell of a grid shows one when clicked
        private byte[] Image(Size? size)
        {
            WaitForRows();
            _windows.WaitForUiIdle();
            var open = _windows.OnUiThread(() => _windows.FindFormControl(FormId).GetVisualDescendants().OfType<ComboBox>()
                .Where(comboBox => comboBox.IsDropDownOpen).ToList());
            if (open.Count == 0)
                return _windows.OnUiThread(() => _windows.FormPng(FormId, size));
            var lists = open.Select(comboBox => WaitForMenu(
                () => comboBox.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault()?.Child,
                @"A drop-down list of the form " + FormId + @" did not open.")).ToList();
            return _windows.OnUiThread(() => _windows.FormPngWithPopups(FormId, lists, size));
        }

        public byte[] GetControlImage(string controlId)
        {
            return _windows.OnUiThread(() => _windows.ControlPng(FormId, controlId));
        }

        public byte[] GetTargetTipImage(IdentityPath path)
        {
            return _windows.OnUiThread(() => _windows.TipPng(FindTargetTree().GetTip?.Invoke(path)
                                                             ?? throw new ArgumentException(@"The target has no data tip.")));
        }

        public ActionResult DragTarget(IdentityPath path, IdentityPath targetPath)
        {
            return _windows.Gesture(() =>
            {
                var tree = FindTargetTree();
                if (tree.Reveal(path) is not { } node || tree.Reveal(targetPath) is not { } target)
                    throw new ArgumentException(@"The document has no such target.");
                tree.Drop(new[] { node }, target);
            });
        }

        private TargetTree FindTargetTree() => new OpenForms(_windows._mainWindow).FindForm(FormId) as TargetTree
                                               ?? throw new ArgumentException(@"The form " + FormId + @" is not the Targets tree.");

        // A grid still running its report shows no rows yet, so its image waits for them
        private void WaitForRows()
        {
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) != null)
                _windows.WaitForReport(FormId);
        }

        /// <summary>
        /// The window with the drop-down menu of <paramref name="control"/> open, as a click on the control opens
        /// it, each submenu on the way to the item at <paramref name="menuPath"/> open too, and the item
        /// highlighted as under the mouse. A width or height of 0 leaves the window the size it shows at.
        /// </summary>
        public byte[] GetImageWithMenu(string control, string menuPath, int width, int height)
        {
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) != null)
                _windows.WaitForReport(FormId);
            MenuFlyout? flyout = null;
            var opened = new List<MenuItem>();
            var contents = new List<Control>();
            try
            {
                _windows.Gesture(() =>
                {
                    if (control == @"Targets" && _windows._mainWindow.TargetsMenu is { } targetsMenu)
                    {
                        // The tree's right-click menu, opened beneath the target selected
                        flyout = ToFlyout(targetsMenu.Build(), PlacementMode.Bottom);
                        flyout.ShowAt(_windows._mainWindow.TargetTree.SelectedRow);
                        return;
                    }
                    if (string.IsNullOrEmpty(control) && new OpenForms(_windows._mainWindow).FindPlot(FormId) is { } plot)
                    {
                        // A graph's right-click menu, opened in the middle of the graph
                        flyout = ToFlyout(plot.BuildContextMenu(), PlacementMode.Center);
                        flyout.ShowAt(plot);
                        return;
                    }
                    var dropDown = _windows.Controls(FormId).Find(control, FormControls.HasMenu, @"drop-down menu");
                    flyout = (MenuFlyout)(dropDown is Button button ? button.Flyout : ((SplitButton)dropDown).Flyout)!;
                    flyout.ShowAt(dropDown);
                });
                var flyoutItems = _windows.OnUiThread(() => flyout!.Items.OfType<MenuItem>().ToList());
                contents.Add(WaitForMenu(() => flyout!.Popup.Child, @"The menu of " + control + @" did not open."));
                IEnumerable<MenuItem> items = flyoutItems;
                // An item whose own text has the separator in it, as a change described by a path of settings
                var segments = _windows.OnUiThread(() => MenuClicker.HasItem(flyoutItems, menuPath))
                    ? new[] { menuPath }
                    : menuPath.Split('>');
                for (int i = 0; i < segments.Length; i++)
                {
                    var level = items;
                    string segment = segments[i];
                    MenuItem? item = null;
                    bool hasSubMenu = false;
                    _windows.Gesture(() =>
                    {
                        item = MenuClicker.FindItem(level, segment);
                        item.IsSelected = true;
                        // The mouse over an item with a submenu opens it, the last item of the path too
                        hasSubMenu = item.HasSubMenu;
                        if (hasSubMenu)
                            item.Open();
                        opened.Add(item);
                    });
                    if (!hasSubMenu)
                    {
                        if (i < segments.Length - 1)
                            throw new ArgumentException(@"The menu item " + segment.Trim() + @" has no submenu.");
                        break;
                    }
                    // The submenu shows in a popup of the item's own, found from an item it shows: a top level of
                    // its own, or, where the platform has none, a layer over the window
                    contents.Add(WaitForMenu(() => item!.Items.OfType<MenuItem>().FirstOrDefault() is { } subItem
                        ? subItem.GetVisualAncestors().OfType<Avalonia.Controls.Primitives.OverlayPopupHost>().FirstOrDefault()
                          ?? TopLevel.GetTopLevel(subItem) as Avalonia.Controls.Primitives.PopupRoot as Control
                        : null, @"The submenu of " + segment.Trim() + @" did not open."));
                    items = _windows.OnUiThread(() => item!.Items.OfType<MenuItem>().ToList());
                }
                Size? size = width > 0 && height > 0 ? new Size(width, height) : null;
                return _windows.OnUiThread(() => _windows.FormPngWithPopups(FormId, contents, size));
            }
            finally
            {
                _windows.Gesture(() =>
                {
                    for (int i = opened.Count - 1; i >= 0; i--)
                    {
                        opened[i].IsSelected = false;
                        opened[i].Close();
                    }
                    flyout?.Hide();
                });
            }
        }

        private static MenuFlyout ToFlyout(ContextMenu menu, PlacementMode placement)
        {
            var menuItems = menu.Items.ToList();
            menu.Items.Clear();
            var flyout = new MenuFlyout { Placement = placement };
            foreach (var menuItem in menuItems)
                flyout.Items.Add(menuItem);
            return flyout;
        }

        // A menu once it shows its items: it opens, and lays its items out, in passes after the one that asked for it
        private Control WaitForMenu(Func<Control?> find, string failure)
        {
            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                _windows.WaitForUiIdle();
                var menu = _windows.OnUiThread(() => find() is { IsEffectivelyVisible: true, Bounds.Width: > MIN_MENU_WIDTH } shown ? shown : null);
                if (menu != null)
                    return menu;
                if (stopwatch.ElapsedMilliseconds > MENU_TIMEOUT_MILLIS)
                    throw new InvalidOperationException(failure);
                Thread.Sleep(REPORT_POLL_MILLIS);
            }
        }

        public ActionResult DockAtEdge(string edge)
        {
            return _windows.Gesture(() => _windows._mainWindow.DockAtEdge(Panel(FormId), Side(edge)));
        }

        public ActionResult DockBeside(string otherFormId, string side)
        {
            return _windows.Gesture(() => _windows._mainWindow.DockBeside(Panel(FormId), Panel(otherFormId), Side(side)));
        }

        private Dock.Model.Core.IDockable Panel(string formId)
        {
            return new OpenForms(_windows._mainWindow).FindDockable(formId)
                   ?? throw new ArgumentException(@"The form " + formId + @" is not a panel of the main window.");
        }

        private static Dock.Model.Core.DockOperation Side(string side)
        {
            if (Enum.TryParse(side, out Dock.Model.Core.DockOperation operation) &&
                operation is Dock.Model.Core.DockOperation.Left or Dock.Model.Core.DockOperation.Right
                    or Dock.Model.Core.DockOperation.Top or Dock.Model.Core.DockOperation.Bottom)
            {
                return operation;
            }
            throw new ArgumentException(side + @" is not a side to dock at. The sides are Left, Right, Top and Bottom.");
        }

        public ActionResult DragGraphXAxis(double xMin, double xMax)
        {
            return _windows.Gesture(() =>
            {
                var graph = new OpenForms(_windows._mainWindow).FindGraph(FormId)
                            ?? throw new ArgumentException(@"The form " + FormId + @" has no graph.");
                if (!graph.DragXAxis(xMin, xMax))
                    throw new InvalidOperationException(@"The graph of the form " + FormId + @" takes no drag beneath its axis.");
            });
        }

        public ActionResult ClickPeakLabel(double time)
        {
            return _windows.Gesture(() =>
            {
                if (new OpenForms(_windows._mainWindow).FindGraph(FormId) is not Graphs.ChromatogramView chromatogram)
                    throw new ArgumentException(@"The form " + FormId + @" has no chromatogram graph.");
                if (!chromatogram.PickPeak(time))
                    throw new InvalidOperationException(@"The graph of the form " + FormId + @" labels no peaks.");
            });
        }

        public IList<string> GetTexts()
        {
            _windows.WaitForUiIdle();
            return _windows.OnUiThread(() =>
            {
                var form = _windows.FindFormControl(FormId);
                return form.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text) && !IsOnActionableControl(text, form))
                    .Select(text => (text.Text!, Location: text.TranslatePoint(new Point(0, 0), form) ?? default))
                    .OrderBy(text => text.Location.Y).ThenBy(text => text.Location.X)
                    .Select(text => text.Item1).ToList();
            });
        }

        // A text on a control the user acts on, such as a button's caption or a list's item, which names the control
        // rather than being read for itself
        private static bool IsOnActionableControl(Visual text, Visual form)
        {
            for (var visual = text.GetVisualParent(); visual != null && !ReferenceEquals(visual, form); visual = visual.GetVisualParent())
            {
                if (visual is Button or TextBox or ComboBox or ListBox or TreeView or MenuItem or TabItem or TextGrid)
                    return true;
            }
            return false;
        }

        public IList<GraphPaneInfo> GetGraphPanes()
        {
            // The graphs draw what the document and selection ask of them in the passes after a change
            _windows.WaitForUiIdle();
            return _windows.OnUiThread(() =>
            {
                var plot = new OpenForms(_windows._mainWindow).FindPlot(FormId)
                           ?? throw new ArgumentException(@"The form " + FormId + @" has no graph.");
                return plot is GraphView graph ? graph.DescribePanes() : GraphView.DescribePlot(plot, GraphView.DescribePlotCurves(plot));
            });
        }

        public ActionResult ZoomGraphX(double xMin, double xMax)
        {
            return _windows.Gesture(() =>
            {
                var graph = new OpenForms(_windows._mainWindow).FindGraph(FormId)
                            ?? throw new ArgumentException(@"The form " + FormId + @" has no graph.");
                graph.DragZoom(xMin, xMax);
            });
        }

        public ActionResult ClickButton(string button)
        {
            return _windows.Gesture(() => FormControls.Click(_windows.Controls(FormId).Find(button, FormControls.IsClickable, @"button")));
        }

        public ActionResult SetValue(string controlId, string value)
        {
            return _windows.Gesture(() => FormControls.SetValue(_windows.Controls(FormId).Find(controlId, FormControls.IsValued, @"field"), value));
        }

        public ActionResult SendKeyStroke(string controlId, string keyStroke)
        {
            return _windows.Gesture(() => FormControls.PressKey(FindKeyTarget(controlId), keyStroke));
        }

        public ActionResult SendText(string controlId, string text)
        {
            return _windows.Gesture(() => FormControls.TypeText(FindKeyTarget(controlId), text));
        }

        // The Targets tree, named by its panel's caption, sends keys on to the box the user types in
        private Control FindKeyTarget(string controlId)
        {
            var openForms = new OpenForms(_windows._mainWindow);
            if (openForms.FindForm(FormId) is TargetTree tree &&
                string.Equals(controlId, openForms.FindDockable(FormId)?.Title, StringComparison.CurrentCultureIgnoreCase))
            {
                return tree.KeyTarget;
            }
            return _windows.Controls(FormId).Find(controlId, _ => true, @"control");
        }

        public string GetValue(string controlId)
        {
            return _windows.OnUiThread(() => FormControls.GetValue(_windows.Controls(FormId).Find(controlId, FormControls.IsValued, @"field")));
        }

        public string[] GetOptions(string controlId)
        {
            return _windows.OnUiThread(() => FormControls.Options(_windows.Controls(FormId).Find(controlId, FormControls.IsList, @"list")));
        }

        public ActionResult CheckItem(string controlId, string item, bool isChecked)
        {
            return _windows.Gesture(() => FormControls.CheckItem(
                _windows.Controls(FormId).Find(controlId, FormControls.IsCheckList, @"list with check boxes"), item, isChecked));
        }

        /// <summary>
        /// Clicks an item of a menu, opened as a user opens it, and posts the click:
        /// a graph's right-click menu, the only menu a graph has, so the control may be empty or name the graph;
        /// the Targets tree's right-click menu, for the selected nodes, which the control may leave out or name "Targets";
        /// a form's drop-down menu, which the control names, as "Reports", or may leave out when the form has
        /// one, or, when the control is empty, the path's first item names, as "Reports > Peptides";
        /// a live report's column menu, the one a click on the column's header shows, which the control names
        /// by the column's caption, as ClickMenuItem("Peptide", "Sort Ascending").
        /// </summary>
        public ActionResult ClickMenuItem(string control, string menuPath)
        {
            // A column's menu is there once the report shows its columns, as a user sees them
            if (!string.IsNullOrEmpty(control) && _windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) != null)
                _windows.WaitForReport(FormId);
            return _windows.Gesture(() =>
            {
                var forms = new OpenForms(_windows._mainWindow);
                var plot = string.IsNullOrEmpty(control) ? forms.FindPlot(FormId) : forms.FindGraph(FormId);
                if (plot != null)
                {
                    new MenuClicker(plot.BuildContextMenu(), @"the graph's right-click menu").Click(menuPath);
                    return;
                }
                // The Targets tree, the only control of its panel, as a graph is, is named by the panel's caption
                var openForms = new OpenForms(_windows._mainWindow);
                if (openForms.FindForm(FormId) is TargetTree &&
                    (string.IsNullOrEmpty(control) ||
                     string.Equals(control.Trim(), openForms.FindDockable(FormId)?.Title, StringComparison.CurrentCultureIgnoreCase)))
                {
                    new MenuClicker(_windows._mainWindow.TargetsMenu.Build(), @"the Targets tree's right-click menu").Click(menuPath);
                    return;
                }
                if (string.IsNullOrEmpty(control) && openForms.FindForm(FormId) is Controls.IContextMenuHost menuHost)
                {
                    var contextMenu = menuHost.BuildContextMenu();
                    if (MenuClicker.HasItem(contextMenu.Items.OfType<MenuItem>(), menuPath))
                    {
                        new MenuClicker(contextMenu, @"the right-click menu of " + FormId).Click(menuPath);
                        return;
                    }
                }
                var controls = _windows.Controls(FormId);
                var reportGrid = _windows.TryFindReportGrid(FormId);
                Control? dropDown = null;
                if (!string.IsNullOrEmpty(control))
                {
                    dropDown = controls.TryFind(control, FormControls.HasMenu);
                }
                else
                {
                    int separator = menuPath.IndexOf('>');
                    if (separator > 0 && controls.TryFind(menuPath.Substring(0, separator).Trim(), FormControls.HasMenu) is { } named)
                    {
                        dropDown = named;
                        menuPath = menuPath.Substring(separator + 1);
                    }
                    else if (reportGrid == null)
                    {
                        dropDown = controls.Find(control, FormControls.HasMenu, @"drop-down menu");
                    }
                }
                if (dropDown != null)
                {
                    var flyout = (MenuFlyout)(dropDown is Button button ? button.Flyout : ((SplitButton)dropDown).Flyout)!;
                    flyout.ShowAt(dropDown);
                    new MenuClicker(flyout, @"the drop-down menu").Click(menuPath, flyout.Hide);
                    return;
                }
                if (reportGrid != null && !string.IsNullOrEmpty(control) && reportGrid.ColumnMenu(control) is { } columnMenu)
                {
                    new MenuClicker(columnMenu, @"the menu of the column " + control).Click(menuPath);
                    return;
                }
                throw new ArgumentException(LlmInstruction.SpaceSeparate(@"No drop-down menu or column", control, @"on the form", FormId + @".",
                    @"Its drop-down menus are:", controls.ListOf(FormControls.HasMenu) + @".",
                    reportGrid == null ? string.Empty : @"Its grid's columns are: " + string.Join(@", ", reportGrid.ColumnCaptions) + @"."));
            });
        }

        // A dialog with a grid to type into has one grid, so the grid's name may be left out, and is not
        // checked. A dialog with a grid to type into and a preview, as the Rule Set Editor, reads the grid
        // typed into; one with only a preview, as the Rule Editor, reads the preview. A live report reads its
        // grid of rows, or, named "replicatePivotDataGridView", the grid of the replicates' own columns it
        // shows when replicates are pivoted.

        public string GetGridText(string gridId)
        {
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) == null)
            {
                if (_windows.OnUiThread(() => _windows.FindEditableGrid(FormId, gridId)) is { } editableGrid)
                    return _windows.OnUiThread(editableGrid.GetText);
                if (_windows.OnUiThread(() => _windows.FindTextGrid(FormId, gridId)) is { } textGrid)
                    return _windows.OnUiThread(textGrid.GetText);
            }
            var grid = _windows.WaitForReport(FormId);
            return _windows.OnUiThread(() => grid.Message is { } message
                ? throw new InvalidOperationException(@"The grid shows no rows. It says: " + message)
                : grid.GetText(gridId));
        }

        /// <summary>
        /// Makes a cell current, as a user's click on it does. In a live report the click follows the
        /// cell's link, as a target's name selects that target, and a replicate's selects the replicate.
        /// </summary>
        public ActionResult SetCurrentCellAddress(string gridId, int column, int row)
        {
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) == null &&
                _windows.OnUiThread(() => _windows.FindEditableGrid(FormId, gridId)) is { } editableGrid)
            {
                return _windows.Gesture(() => editableGrid.SetCurrentCell(column, row));
            }
            // A read-only preview has no current cell: the row is scrolled to, as a user scrolls to read it
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) == null &&
                _windows.OnUiThread(() => _windows.FindTextGrid(FormId, gridId)) is { } textGrid)
            {
                return _windows.Gesture(() => textGrid.ScrollToRow(row));
            }
            var grid = _windows.WaitForReport(FormId);
            return _windows.Gesture(() => grid.SetCurrentCell(gridId, column, row));
        }

        /// <summary>Clicks an image a cell of a live report's grid of rows shows beside its text.</summary>
        public ActionResult ClickCellImage(string gridId, int column, int row, int image)
        {
            var grid = _windows.WaitForReport(FormId);
            return _windows.Gesture(() => grid.ClickCellImage(column, row, image));
        }

        /// <summary>Clicks a cell of a dialog's grid that is a button or a link.</summary>
        public ActionResult ClickCell(string gridId, int column, int row)
        {
            if (_windows.OnUiThread(() => _windows.FindEditableGrid(FormId, gridId)) is { } editableGrid)
                return _windows.Gesture(() => editableGrid.ClickCell(column, row));
            if (_windows.OnUiThread(() => _windows.FindTextGrid(FormId, gridId)) is { } textGrid)
                return _windows.Gesture(() => textGrid.ClickCell(column, row));
            throw new ArgumentException(FormId + @" has no grid with buttons or links.");
        }

        /// <summary>Selects rows of a live report's grid of rows, as clicking and Ctrl+clicking them does.</summary>
        public ActionResult SelectGridRows(string gridId, int[] rows)
        {
            var grid = _windows.WaitForReport(FormId);
            if (_windows.OnUiThread(() => grid.IsReplicateGrid(gridId)))
                throw new ArgumentException(@"The rows of " + ReportGridView.REPLICATE_GRID_NAME + @" cannot be selected.");
            return _windows.Gesture(() => grid.SelectRows(rows));
        }

        public ActionResult SetGridText(string gridId, string text)
        {
            if (_windows.OnUiThread(() => _windows.TryFindReportGrid(FormId)) == null &&
                _windows.OnUiThread(() => _windows.FindEditableGrid(FormId, gridId)) is { } editableGrid)
            {
                int pasted = 0;
                var result = _windows.Gesture(() => pasted = editableGrid.Paste(text));
                return result.Completed
                    ? new ActionResult { Completed = true, Message = string.Format(CultureInfo.InvariantCulture, @"Set {0} cells.", pasted) }
                    : result;
            }
            var grid = _windows.WaitForReport(FormId);
            int cellCount = _windows.OnUiThread(() => grid.Paste(text));
            return new ActionResult
            {
                Completed = true,
                Message = cellCount == 0
                    ? @"No cell changed: the columns the text covers are read-only."
                    : string.Format(CultureInfo.InvariantCulture, @"Set {0} cells.", cellCount),
            };
        }

        public ActionResult DismissWithButton(string button)
        {
            return _windows.Dismiss(FormId, controls => FormControls.Click(controls.Find(button, FormControls.IsClickable, @"button")));
        }

        public ActionResult DismissWithAcceptButton()
        {
            return _windows.Dismiss(FormId, controls => FormControls.Click(controls.DefaultButton ?? throw new InvalidOperationException(
                LlmInstruction.SpaceSeparate(@"The form", FormId, @"has no default button. Click the button to use with",
                    @"click_form_button or dismiss_with_button."))));
        }

        /// <summary>
        /// Closes a dialog as its Cancel button does, or, for a panel of the main window that can be closed,
        /// as a graph, closes the panel as the close button on its tab does.
        /// </summary>
        public ActionResult DismissWithCancelButton()
        {
            if (_windows.OnUiThread(() => new OpenForms(_windows._mainWindow).FindDockable(FormId)) is { } dockable)
            {
                return _windows.Gesture(() =>
                {
                    if (!_windows._mainWindow.ClosePanel(dockable))
                    {
                        throw new InvalidOperationException(LlmInstruction.SpaceSeparate(@"The panel", FormId,
                            @"cannot be closed."));
                    }
                });
            }
            return _windows.Dismiss(FormId, controls =>
            {
                if (controls.CancelButton is { } cancel)
                    FormControls.Click(cancel);
                else
                    _windows.FindDialog(FormId).Close();
            });
        }
    }
}
