using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IisOps.Core;

namespace IisOps.Desktop;

public partial class TerminalView : UserControl
{
    private readonly TerminalSession _session;
    private readonly FileLog _log;
    private static readonly DependencyProperty SiteNameProperty = DependencyProperty.RegisterAttached("SiteName", typeof(string), typeof(TerminalView));
    private static readonly DependencyProperty StatusSiteProperty = DependencyProperty.RegisterAttached("StatusSite", typeof(string), typeof(TerminalView));
    private readonly Brush _text = Freeze("#CCCCCC");
    private readonly Brush _prompt = Freeze("#16C60C");
    private readonly Brush _header = Freeze("#FFFFFF");
    private readonly Brush _idle = Freeze("#F9F1A5");
    private readonly Brush _stopped = Freeze("#8A8A8A");
    private readonly Brush _mixed = Freeze("#3A96DD");
    private readonly Brush _starting = Freeze("#3B78FF");
    private readonly Brush _error = Freeze("#E74856");
    private readonly Brush _unknown = Freeze("#C19C00");
    private Popup? _sitePopup;
    private Border? _siteMark;
    private Rect _siteLane;
    private DispatcherTimer? _siteHide;
    private ContextMenu? _siteMenu;
    private string? _sitePopupName;
    private DateTime _hoverAt;
    private int _paint;
    private int _historyCursor;
    private int _statsFrom = -1;
    private int _tabCycle;
    private string? _tabBase;
    private int _tabCaret;
    private string _draft = "";
    private bool _busy;
    private CancellationTokenSource? _run;

    public TerminalView(TerminalSession session, FileLog log)
    {
        _session = session;
        _log = log;
        _historyCursor = session.History.Entries.Count;
        InitializeComponent();
        ShowPrompt();
        Output.PreviewMouseMove += Output_MouseMove;
        Scroller.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange != 0)
            {
                FitWidth();
            }

            HideSitePopup();
            if (Scroller.HorizontalOffset != 0)
            {
                Scroller.ScrollToHorizontalOffset(0);
            }
        };
        AppendLine([new TextPiece("IIS Ops。输入 help 查看用法。", null)]);
        AppendLine([new TextPiece("iis ps 只打印一次。需要新数据时再执行一次。", null)]);
        Loaded += (_, _) =>
        {
            AttachScrollChrome();
            FitWidth();
            AlignPrompt();
            FocusInput();
        };
        SizeChanged += (_, _) =>
        {
            FitWidth();
            AlignPrompt();
        };
    }

    public Action<string, string>? DeployRequested { get; set; }

    public Action<string>? ExploreRequested { get; set; }

    public event EventHandler? LocationChanged;

    public string LocationTitle
    {
        get
        {
            var text = _session.Prompt;
            var start = text.IndexOf(' ');
            var end = text.LastIndexOf('>');
            if (start < 0 || end <= start)
            {
                return "IIS Ops";
            }

            var path = text[(start + 1)..end];
            var name = Path.GetFileName(path.TrimEnd('\\'));
            return string.IsNullOrEmpty(name) ? path : name;
        }
    }

    public void WriteLines(IReadOnlyList<string> lines, string? status = null)
    {
        AppendLines(lines.Select(line => new TerminalLine([new TextPiece(line, status)])));
        FocusInput();
    }

    public void CancelRun() => _run?.Cancel();

    public void FocusInput()
    {
        CommandInput.Focus();
        Keyboard.Focus(CommandInput);
    }

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            ApplyTab();
            return;
        }

        _tabBase = null;
        if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            CopyOutputSelection(false);
            return;
        }

        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Interrupt();
            return;
        }

        if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            var edited = LineEdit.DeleteWordBackward(InputText(), InputCaret());
            SetInput(edited.Text, edited.Caret);
            FocusInput();
            return;
        }

        if (IsPaste(e))
        {
            e.Handled = true;
            PasteIntoInput();
            return;
        }

        if (CommandInput.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Submit();
        }
    }

    private void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && CommandInput.Selection.IsEmpty && InputCaret() == 0)
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveHistory(-1);
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveHistory(1);
            return;
        }

        if (e.Key == Key.Enter && !_busy)
        {
            e.Handled = true;
            if (LineContinuation.EndsWithContinuation(InputText()))
            {
                Insert("\n");
                return;
            }

            Submit();
        }
    }

    private void View_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        _tabBase = null;
        if (CommandInput.IsKeyboardFocusWithin || e.Text.Length == 0)
        {
            return;
        }

        e.Handled = true;
        Insert(e.Text);
    }

    private void View_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject outputSource && Inside(Output, outputSource)
            && TrySite(e.GetPosition(Output), out var site, out var arrow)
            && arrow
            && site is not null)
        {
            e.Handled = true;
            OpenSiteMenu(site);
            return;
        }

        if (e.OriginalSource is not DependencyObject source || Inside(Output, source) || Inside(CommandInput, source) || InsideScrollBar(source))
        {
            return;
        }

        FocusInput();
        e.Handled = true;
    }

    private void View_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && Inside(Output, source) && HasOutputSelection())
        {
            return;
        }

        FocusInput();
    }

    private void View_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (HasOutputSelection())
        {
            CopyOutputSelection(true);
            return;
        }

        if (e.OriginalSource is DependencyObject source && Inside(Output, source))
        {
            var point = e.GetPosition(Output);
            if (TryStatus(point, out var statusSite) && statusSite is not null)
            {
                OpenStatusMenu(statusSite);
                return;
            }

            if (TrySite(point, out var site, out _) && site is not null)
            {
                OpenSiteMenu(site);
                return;
            }
        }

        PasteIntoInput();
    }

    private void View_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void View_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            var path = files[0].Contains(' ') ? "\"" + files[0] + "\"" : files[0];
            Insert(path);
        }
    }

    private async void Submit()
    {
        if (_busy)
        {
            return;
        }

        var typed = InputText();
        if (string.IsNullOrWhiteSpace(typed))
        {
            Echo("");
            SetInput("", 0);
            FocusInput();
            return;
        }

        if (!_session.History.TryExpand(typed, out var executed, out var bangError))
        {
            Echo(typed);
            SetInput("", 0);
            AppendLine([new TextPiece(bangError ?? "没有这条记录。", "Error")]);
            FocusInput();
            return;
        }

        Echo(executed);
        SetInput("", 0);
        _session.History.Append(executed);
        _historyCursor = _session.History.Entries.Count;
        _draft = "";
        UpdateViewWidth();
        _busy = true;
        PromptRow.Visibility = Visibility.Collapsed;
        _run = new CancellationTokenSource();
        var run = _run;
        try
        {
            var pending = _session.ExecuteAsync(executed, run.Token);
            TerminalResponse response;
            try
            {
                response = await pending.WaitAsync(run.Token);
            }
            catch (OperationCanceledException)
            {
                _ = pending.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
                AppendLine([new TextPiece("^C", null)]);
                return;
            }

            if (response.Action == TerminalAction.Clear)
            {
                Output.Document.Blocks.Clear();
                FitWidth();
                return;
            }

            if (response.Action == TerminalAction.Stats)
            {
                await WatchStatsAsync(run.Token);
                return;
            }

            AppendLines(response.Lines);

            if (response.Lines.Any(line => line.Pieces.Any(piece => piece.Status == "Error")) && _log.CurrentPath is { } path)
            {
                AppendLine([new TextPiece($"日志：{path}", "Error")]);
            }

            if (response.Action == TerminalAction.Exit)
            {
                Window.GetWindow(this)?.Close();
            }
        }
        catch (OperationCanceledException)
        {
            AppendLine([new TextPiece("^C", null)]);
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Terminal", "命令没有完成");
            _log.WriteException(ex);
            AppendLine([new TextPiece("命令没有完成。日志里有异常类型和 HResult。", "Error")]);
        }
        finally
        {
            _busy = false;
            run.Dispose();
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }

            PromptRow.Visibility = Visibility.Visible;
            ShowPrompt();
            LocationChanged?.Invoke(this, EventArgs.Empty);
            FocusInput();
            Scroller.ScrollToEnd();
        }
    }

    private async Task WatchStatsAsync(CancellationToken cancellationToken)
    {
        _statsFrom = Output.Document.Blocks.Count;
        var placed = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            var lines = await _session.ReadStatsAsync(_session.PendingStatsFilter, cancellationToken);
            if (!HasOutputSelection())
            {
                ReplaceFrom(_statsFrom, lines);
                if (!placed)
                {
                    FitWidth();
                    Scroller.ScrollToEnd();
                }

                placed = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    private void ReplaceFrom(int index, IReadOnlyList<TerminalLine> lines)
    {
        _paint++;
        var blocks = Output.Document.Blocks.ToList();
        var existing = Math.Max(0, blocks.Count - index);
        var shared = Math.Min(existing, lines.Count);
        for (var i = 0; i < shared; i++)
        {
            if (blocks[index + i] is not Paragraph paragraph)
            {
                continue;
            }

            paragraph.Inlines.Clear();
            AddPieces(paragraph, lines[i].Pieces);
        }

        for (var i = blocks.Count - 1; i >= index + shared; i--)
        {
            Output.Document.Blocks.Remove(blocks[i]);
        }

        for (var i = shared; i < lines.Count; i++)
        {
            AppendLine(lines[i].Pieces);
        }

        _paint--;
    }

    private void ApplyTab()
    {
        if (_tabBase is null)
        {
            _tabBase = InputText();
            _tabCaret = InputCaret();
            _tabCycle = 0;
        }

        var completed = _session.Complete(_tabBase, _tabCaret, _tabCycle);
        _tabCycle++;
        SetInput(completed.Text, completed.Caret);
        FocusInput();
    }

    private void Interrupt()
    {
        if (_busy)
        {
            _run?.Cancel();
            return;
        }

        Echo(InputText() + "^C");
        SetInput("", 0);
        FocusInput();
    }

    private void Echo(string command)
    {
        var lines = command.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        AppendLine([new TextPiece(_session.Prompt + " ", "Prompt"), new TextPiece(lines[0], null)]);
        for (var i = 1; i < lines.Length; i++)
        {
            AppendLine([new TextPiece(lines[i], null)]);
        }
    }

    private void MoveHistory(int delta)
    {
        var entries = _session.History.Entries;
        if (entries.Count == 0)
        {
            return;
        }

        if (_historyCursor == entries.Count)
        {
            _draft = InputText();
        }

        _historyCursor = Math.Clamp(_historyCursor + delta, 0, entries.Count);
        var recalled = _historyCursor == entries.Count ? _draft : entries[_historyCursor];
        SetInput(recalled, recalled.Length);
        FocusInput();
    }

    private void Insert(string text)
    {
        if (!CommandInput.Selection.IsEmpty)
        {
            new TextRange(CommandInput.Selection.Start, CommandInput.Selection.End).Text = "";
        }

        if (text == "\n")
        {
            CommandInput.CaretPosition = CommandInput.CaretPosition.InsertLineBreak();
        }
        else
        {
            CommandInput.CaretPosition.InsertTextInRun(text);
        }

        FocusInput();
    }

    private void PasteIntoInput()
    {
        try
        {
            if (!Clipboard.ContainsText())
            {
                FocusInput();
                return;
            }

            var text = LineContinuation.Join(Clipboard.GetText()).Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
            Insert(text);
        }
        catch (Exception ex) when (ex is ExternalException or UnauthorizedAccessException)
        {
            FocusInput();
        }
    }

    private void CopyOutputSelection(bool clear)
    {
        try
        {
            if (Output.Selection.IsEmpty)
            {
                return;
            }

            var text = Output.Selection.Text;
            if (text.Length > 0)
            {
                Clipboard.SetText(text);
            }

            if (clear)
            {
                var end = Output.Document.ContentEnd;
                Output.Selection.Select(end, end);
            }
        }
        catch (Exception ex) when (ex is ExternalException or UnauthorizedAccessException or InvalidOperationException)
        {
        }

        FocusInput();
    }

    private bool HasOutputSelection()
    {
        try
        {
            return !Output.Selection.IsEmpty;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void AppendLines(IEnumerable<TerminalLine> lines)
    {
        _paint++;
        foreach (var line in lines)
        {
            AppendLine(line.Pieces);
        }

        _paint--;
        FitWidth();
        Scroller.ScrollToEnd();
    }

    private void AppendLine(IReadOnlyList<TextPiece> pieces)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        AddPieces(paragraph, pieces);
        Output.Document.Blocks.Add(paragraph);
        if (_paint == 0)
        {
            FitWidth();
            Scroller.ScrollToEnd();
        }
    }

    private void ShowPrompt()
    {
        PromptLabel.Text = _session.Prompt + " ";
        SyncPromptIndent();
    }

    private string InputText()
    {
        var text = new TextRange(CommandInput.Document.ContentStart, CommandInput.Document.ContentEnd).Text;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    private int InputCaret()
    {
        var text = new TextRange(CommandInput.Document.ContentStart, CommandInput.CaretPosition).Text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return text.EndsWith('\n') && CommandInput.CaretPosition.GetPointerContext(LogicalDirection.Backward) != TextPointerContext.Text
            ? Math.Max(0, text.Length - 1)
            : text.Length;
    }

    private void SetInput(string text, int caret)
    {
        if (CommandInput.Document.Blocks.FirstBlock is not Paragraph paragraph)
        {
            paragraph = new Paragraph { Margin = new Thickness(0) };
            CommandInput.Document.Blocks.Clear();
            CommandInput.Document.Blocks.Add(paragraph);
        }

        paragraph.Inlines.Clear();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var parts = normalized.Split('\n');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                paragraph.Inlines.Add(new LineBreak());
            }

            if (parts[i].Length > 0)
            {
                paragraph.Inlines.Add(new Run(parts[i]));
            }
        }

        SyncPromptIndent();
        caret = Math.Clamp(caret, 0, normalized.Length);
        CommandInput.CaretPosition = PointerAt(caret) ?? CommandInput.Document.ContentEnd;
    }

    private TextPointer? PointerAt(int index)
    {
        var pointer = CommandInput.Document.ContentStart;
        while (pointer is not null && index > 0)
        {
            var context = pointer.GetPointerContext(LogicalDirection.Forward);
            if (context == TextPointerContext.Text)
            {
                var run = pointer.GetTextInRun(LogicalDirection.Forward);
                if (run.Length >= index)
                {
                    return pointer.GetPositionAtOffset(index);
                }

                index -= run.Length;
                pointer = pointer.GetPositionAtOffset(run.Length);
                continue;
            }

            if (context == TextPointerContext.ElementStart && pointer.GetAdjacentElement(LogicalDirection.Forward) is LineBreak)
            {
                index--;
            }

            var next = pointer.GetNextContextPosition(LogicalDirection.Forward);
            if (next is null || next.CompareTo(pointer) == 0)
            {
                break;
            }

            pointer = next;
        }

        return pointer;
    }

    private void SyncPromptIndent()
    {
        if (CommandInput.Document.Blocks.FirstBlock is Paragraph paragraph)
        {
            paragraph.TextIndent = Measure(PromptLabel.Text);
        }
    }

    private void AddPieces(Paragraph paragraph, IReadOnlyList<TextPiece> pieces)
    {
        paragraph.Margin = new Thickness(0);
        foreach (var piece in pieces)
        {
            if (piece.SiteAnchor is not null || piece.Text.Length <= 1)
            {
                paragraph.Inlines.Add(RunFor(piece.Text, piece));
                continue;
            }

            foreach (var rune in piece.Text.EnumerateRunes())
            {
                paragraph.Inlines.Add(RunFor(rune.ToString(), piece));
            }
        }
    }

    private Run RunFor(string text, TextPiece piece)
    {
        var run = new Run(text) { Foreground = BrushFor(piece.Status) };
        if (piece.SiteAnchor is { } site)
        {
            run.SetValue(SiteNameProperty, site);
        }

        if (piece.StatusSite is { } statusSite)
        {
            run.SetValue(StatusSiteProperty, statusSite);
        }

        return run;
    }

    private void AttachScrollChrome()
    {
        Scroller.ApplyTemplate();
        ScrollChrome.Attach(Scroller.Template.FindName("PART_VerticalScrollBar", Scroller) as ScrollBar);
    }

    private void Output_MouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Output);
        var onSite = TrySite(point, out var hoverSite, out var arrow);
        Output.ForceCursor = arrow;
        Output.Cursor = arrow ? Cursors.Hand : Cursors.IBeam;
        if (onSite && hoverSite is not null)
        {
            CancelSiteHide();
            if (arrow || _sitePopup?.IsOpen == true)
            {
                ShowArrow(point, hoverSite);
            }
            else
            {
                ShowArrow(point, hoverSite);
            }

            return;
        }

        if (OverSiteChrome(point))
        {
            CancelSiteHide();
            Output.ForceCursor = true;
            Output.Cursor = Cursors.Hand;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            HideSitePopup();
            return;
        }

        if (DateTime.UtcNow - _hoverAt < TimeSpan.FromMilliseconds(40))
        {
            return;
        }

        _hoverAt = DateTime.UtcNow;
        TextPointer? pointer;
        try
        {
            pointer = Output.GetPositionFromPoint(point, false);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (pointer?.Parent is Run run && run.GetValue(SiteNameProperty) is string site)
        {
            CancelSiteHide();
            ShowSitePopup(run, site);
            return;
        }

        ScheduleSiteHide();
    }

    private void ShowSitePopup(Run run, string site)
    {
        EnsureSitePopup();
        if (_sitePopupName == site && _sitePopup!.IsOpen)
        {
            return;
        }

        _sitePopupName = site;
        var rect = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        _siteLane = rect.IsEmpty
            ? Rect.Empty
            : new Rect(rect.Right - 8, rect.Top - 14, 56, Math.Max(rect.Height, 1) + 28);
        _sitePopup!.HorizontalOffset = rect.Right;
        _sitePopup.VerticalOffset = rect.Top - 6;
        _siteMark!.BeginAnimation(UIElement.OpacityProperty, null);
        _siteMark.Opacity = 0;
        _sitePopup.IsOpen = true;
        _siteMark.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    private void EnsureSitePopup()
    {
        if (_sitePopup is not null)
        {
            return;
        }

        var glyph = new TextBlock
        {
            Text = "▾",
            Foreground = _text,
            FontFamily = Output.FontFamily,
            FontSize = Output.FontSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _siteMark = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 12, 12, 12)),
            Cursor = Cursors.Hand,
            Padding = new Thickness(10, 8, 18, 8),
            Child = glyph,
        };
        _siteMark.MouseEnter += (_, _) => CancelSiteHide();
        _siteMark.MouseLeave += (_, _) =>
        {
            if (_siteMenu?.IsOpen != true)
            {
                ScheduleSiteHide();
            }
        };
        _siteMark.MouseLeftButtonDown += (_, args) =>
        {
            args.Handled = true;
            CancelSiteHide();
            OpenSiteMenu();
        };
        _sitePopup = new Popup
        {
            Child = _siteMark,
            Placement = PlacementMode.Relative,
            PlacementTarget = Output,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
            StaysOpen = true,
        };
    }

    private void ShowArrow(Point point, string site)
    {
        TextPointer? pointer;
        try
        {
            pointer = Output.GetPositionFromPoint(point, false);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (pointer?.Parent is Run run && run.GetValue(SiteNameProperty) is string)
        {
            ShowSitePopup(run, site);
        }
    }

    private bool TrySite(Point point, out string? site, out bool arrow)
    {
        site = null;
        arrow = false;
        TextPointer? pointer;
        try
        {
            pointer = Output.GetPositionFromPoint(point, false);
        }
        catch (InvalidOperationException)
        {
            pointer = null;
        }

        if (pointer?.Parent is Run run && run.GetValue(SiteNameProperty) is string name)
        {
            site = name;
            var end = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            var top = end.Top;
            var height = end.Height;
            if (end.IsEmpty || height < 1)
            {
                top = point.Y - 8;
                height = 18;
            }

            _laneSite = name;
            _siteLane = new Rect(end.IsEmpty ? point.X : end.Right - 4, top - 6, 48, height + 12);
            arrow = point.X >= _siteLane.X;
            return true;
        }

        if (_siteLane.Width > 0 && _siteLane.Contains(point) && _laneSite is not null)
        {
            site = _laneSite;
            arrow = true;
            return true;
        }

        return false;
    }

    private string? _laneSite;

    private bool TryStatus(Point point, out string? site)
    {
        site = null;
        TextPointer? pointer;
        try
        {
            pointer = Output.GetPositionFromPoint(point, false);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (pointer?.Parent is Run run && run.GetValue(StatusSiteProperty) is string name)
        {
            site = name;
            return true;
        }

        return false;
    }

    private void OpenStatusMenu(string site)
    {
        _siteMenu = new ContextMenu
        {
            Style = (Style)FindResource("SiteMenu"),
            Placement = PlacementMode.MousePoint,
        };
        _siteMenu.Items.Add(Item("Details", () => ShowApplications(site)));
        _siteMenu.IsOpen = true;
    }

    private void ShowApplications(string siteName)
    {
        var site = _session.Sites.FirstOrDefault(item => item.Name.Equals(siteName, StringComparison.OrdinalIgnoreCase));
        var window = new ApplicationsWindow(siteName, site?.Applications ?? []) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void OpenSiteMenu(string? siteName = null)
    {
        var site = siteName ?? _sitePopupName;
        if (site is null)
        {
            return;
        }

        _sitePopupName = site;
        HideSitePopup();
        _sitePopupName = site;
        _siteMenu = new ContextMenu
        {
            Style = (Style)FindResource("SiteMenu"),
            Placement = PlacementMode.MousePoint,
        };
        _siteMenu.Closed += (_, _) =>
        {
            if (_siteMark?.IsMouseOver != true)
            {
                HideSitePopup();
            }
        };
        foreach (var target in _session.DeployTargets(site).OrderBy(item => item.Sort))
        {
            var name = target.Name;
            _siteMenu.Items.Add(Item(name, () => DeployRequested?.Invoke(site, name)));
        }

        _siteMenu.Items.Add(Item("_Explore", () => ExploreRequested?.Invoke(site)));
        _siteMenu.IsOpen = true;
    }

    private MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header, Style = (Style)FindResource("SiteMenuItem") };
        item.Click += (_, _) => action();
        return item;
    }

    private bool OverSiteChrome(Point outputPoint)
    {
        if (_siteMenu?.IsOpen == true)
        {
            return true;
        }

        if (_sitePopup?.IsOpen != true)
        {
            return false;
        }

        if (_sitePopup.IsMouseOver || _siteMark?.IsMouseOver == true)
        {
            return true;
        }

        return _siteLane.Width > 0 && _siteLane.Contains(outputPoint);
    }

    private void ScheduleSiteHide()
    {
        if (_sitePopup?.IsOpen != true || _siteMenu?.IsOpen == true)
        {
            return;
        }

        _siteHide ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _siteHide.Stop();
        _siteHide.Tick -= SiteHide_Tick;
        _siteHide.Tick += SiteHide_Tick;
        _siteHide.Start();
    }

    private void SiteHide_Tick(object? sender, EventArgs e)
    {
        _siteHide?.Stop();
        if (_siteMenu?.IsOpen == true || _sitePopup?.IsMouseOver == true || _siteMark?.IsMouseOver == true)
        {
            return;
        }

        HideSitePopup();
    }

    private void CancelSiteHide() => _siteHide?.Stop();

    private void HideSitePopup()
    {
        CancelSiteHide();
        _siteLane = Rect.Empty;
        if (_sitePopup is not null)
        {
            _sitePopup.IsOpen = false;
        }

        _sitePopupName = null;
    }

    private void AlignPrompt()
    {
        PromptLabel.FontFamily = Output.FontFamily;
        PromptLabel.FontSize = Output.FontSize;
        CommandInput.FontFamily = Output.FontFamily;
        CommandInput.FontSize = Output.FontSize;
        if (PresentationSource.FromVisual(Output) is null)
        {
            return;
        }

        try
        {
            var pointer = Output.Document.ContentStart.GetNextInsertionPosition(LogicalDirection.Forward);
            if (pointer is null)
            {
                return;
            }

            var rect = pointer.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty || rect.Height < 1)
            {
                return;
            }

            var point = Output.TranslatePoint(new Point(rect.X, 0), Host);
            PromptRow.Margin = new Thickness(Math.Max(0, point.X), 0, 0, 0);
            PromptRow.Height = double.NaN;
            PromptRow.MinHeight = rect.Height;
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void UpdateViewWidth()
    {
        var charWidth = Math.Max(1, Measure("n"));
        var viewport = Scroller.ViewportWidth > 1 ? Scroller.ViewportWidth : Math.Max(0, ActualWidth - 24);
        _session.ViewWidth = Math.Max(40, (int)(viewport / charWidth));
    }

    private void FitWidth()
    {
        var viewport = Scroller.ViewportWidth > 1 ? Scroller.ViewportWidth : Math.Max(0, ActualWidth - 24);
        if (viewport <= 1)
        {
            return;
        }

        Scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Output.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Output.Document.PageWidth = viewport;
        Output.Width = viewport;
        PromptRow.Width = viewport;
        PromptLabel.MaxWidth = viewport;
        CommandInput.Document.PageWidth = viewport;
        SyncPromptIndent();
        Host.Width = viewport;
        Host.MinWidth = 0;
        if (Scroller.HorizontalOffset != 0)
        {
            Scroller.ScrollToHorizontalOffset(0);
        }

        Output.ScrollToHorizontalOffset(0);
    }

    private double Measure(string text)
    {
        var dpi = PresentationSource.FromVisual(this) is null ? 1d : VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(Output.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            Output.FontSize,
            Brushes.Black,
            dpi);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private Brush BrushFor(string? status) => status switch
    {
        "Header" => _header,
        "Prompt" or "Running" or "Directory" => _prompt,
        "Idle" or "Warning" => _idle,
        "Stopped" => _stopped,
        "Mixed" => _mixed,
        "Starting" => _starting,
        "Stopping" or "Error" => _error,
        "Unknown" => _unknown,
        _ => _text,
    };

    private static bool InsideScrollBar(DependencyObject child)
    {
        for (var node = child; node is not null; node = Next(node))
        {
            if (node is ScrollBar)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Inside(DependencyObject parent, DependencyObject child)
    {
        for (var node = child; node is not null; node = Next(node))
        {
            if (ReferenceEquals(node, parent))
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? Next(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    private static bool IsPaste(KeyEventArgs e) =>
        (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);

    private static SolidColorBrush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
