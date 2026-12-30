using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Snet.Deploy;

/// <summary>命令台视图仅处理键盘、焦点和输出滚动，连接与命令状态由视图模型维护。</summary>
public partial class TerminalPanel : UserControl
{
    bool followOutput = true;
    bool scrollPending;
    double readingOffset;
    private Window? host;
    private readonly TerminalColorizer colorizer;

    /// <summary>使工作台的离线提示始终处于命令台可用区域中央。</summary>
    public static readonly DependencyProperty PromptMarginProperty = DependencyProperty.Register(nameof(PromptMargin),
        typeof(Thickness), typeof(TerminalPanel), new PropertyMetadata(new Thickness()));

    /// <summary>快捷命令侧栏开启时给共用的连接状态预留空间。</summary>
    public Thickness PromptMargin
    {
        get => (Thickness)GetValue(PromptMarginProperty);
        private set => SetValue(PromptMarginProperty, value);
    }

    /// <summary>在进入命令台或会话就绪时定位输入框。</summary>
    public TerminalPanel()
    {
        InitializeComponent();
        colorizer = new TerminalColorizer(TerminalOutput);
        DataObject.AddPastingHandler(TerminalInput, CheckPaste);
        DataObject.AddPastingHandler(SudoInput, CheckPaste);
        SudoInput.IsVisibleChanged += HandleInputState;
        InputNotice.IsVisibleChanged += HandleInputState;
        DataContextChanged += (_, e) =>
        {
            SudoInput.Password = "";
            if (e.OldValue is TerminalViewModel previous)
                PropertyChangedEventManager.RemoveHandler(previous, HandleOutputChanged, nameof(TerminalViewModel.Frame));
            if (e.NewValue is TerminalViewModel current)
                PropertyChangedEventManager.AddHandler(current, HandleOutputChanged, nameof(TerminalViewModel.Frame));
            followOutput = true;
            readingOffset = 0;
            colorizer.Display(TerminalFrame.Empty);
            UpdateOutput();
        };
        TerminalInput.IsVisibleChanged += HandleInputState;
        TerminalInput.IsEnabledChanged += HandleInputState;
        QuickPane.ReturnToInput = MoveCaretToEnd;
        QuickPane.IsVisibleChanged += (_, _) => UpdateMargin();
        QuickPane.SizeChanged += (_, _) => UpdateMargin();
        // 仅约束实际宽度，不改写手动设置。放大窗口后恢复用户原先的面板宽度。
        SizeChanged += (_, _) => QuickPane.MaxWidth = Math.Clamp(Math.Floor(ActualWidth - 300), 220, 360);
        QuickSplitter.LostMouseCapture += (_, _) =>
        {
            if (QuickPane.IsVisible && QuickPane.DataContext is QuickPanelViewModel panel)
                panel.Resize(QuickPane.ActualWidth);
        };
        IsVisibleChanged += UpdateQuickPanel;
        IsVisibleChanged += (_, _) => UpdateOutput();
        Loaded += (_, _) =>
        {
            host = Window.GetWindow(this);
            if (host != null) host.PreviewKeyDown += HandleQuickKey;
        };
        Unloaded += (_, _) =>
        {
            if (host != null) host.PreviewKeyDown -= HandleQuickKey;
            host = null;
        };
    }

    /// <summary>其他页签不受侧栏宽度影响。</summary>
    private void UpdateMargin() => PromptMargin = QuickPane.IsVisible
        ? new Thickness(0, 0, QuickPane.ActualWidth + 4, 0) : new Thickness();

    /// <summary>首次显示时加载命令库，离开命令台收起未固定的侧栏。</summary>
    /// <param name="sender">当前命令台。</param>
    /// <param name="e">可见性状态。</param>
    private async void UpdateQuickPanel(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (QuickPane.DataContext is not QuickPanelViewModel panel) return;
        if (!IsVisible)
        {
            if (!panel.Pinned) panel.IsOpen = false;
            return;
        }
        await panel.InitializeAsync();
        if (IsVisible && QuickPane.DataContext == panel)
        {
            QuickPane.Width = panel.Width;
            panel.Relocalize();
        }
    }

    /// <summary>闪电切换侧栏，恢复终端原有输入焦点。</summary>
    /// <param name="sender">工具栏按钮。</param>
    /// <param name="e">点击事件。</param>
    private void ToggleQuick(object sender, RoutedEventArgs e)
    {
        if (QuickPane.DataContext is not QuickPanelViewModel panel) return;
        panel.IsOpen = !panel.IsOpen;
        if (panel.IsOpen) QuickPane.FocusSearch();
        else MoveCaretToEnd();
    }

    /// <summary>命令台可见时响应 Ctrl+K，输入密码时不转移焦点。</summary>
    /// <param name="sender">宿主窗口。</param>
    /// <param name="e">按键事件。</param>
    private void HandleQuickKey(object sender, KeyEventArgs e)
    {
        if (!IsVisible || SudoInput.IsVisible || e.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control ||
            QuickPane.DataContext is not QuickPanelViewModel panel)
            return;
        e.Handled = true;
        panel.IsOpen = true;
        QuickPane.FocusSearch();
    }

    /// <summary>拒绝多行、控制字符或会被输入框截断的粘贴，避免发送半条命令。</summary>
    /// <param name="sender">普通命令或独立口令输入框。</param>
    /// <param name="e">当前粘贴操作。</param>
    void CheckPaste(object sender, DataObjectPastingEventArgs e)
    {
        var input = (TextBox)sender;
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || text.Any(char.IsControl) ||
            text.Length > input.MaxLength - input.Text.Length + input.SelectionLength)
        {
            e.CancelCommand();
            if (DataContext is TerminalViewModel terminal)
                terminal.RejectPaste();
        }
    }

    /// <summary>等待可见性和绑定更新完毕，仅在输入框可用时接收键盘焦点。</summary>
    /// <param name="sender">命令输入框。</param>
    /// <param name="e">输入框可见性或可用性变化。</param>
    void HandleInputState(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender == SudoInput && e.NewValue is false)
        {
            bool expired = SudoInput.Password.Length > 0 && DataContext is TerminalViewModel { CanEnterCommand: true };
            SudoInput.Password = "";
            // 提示在打字过程中超时，后续字符不能自动落入普通命令行。
            if (expired)
                Dispatcher.InvokeAsync(() =>
                {
                    if (TerminalInput.IsVisible && MenuFocus.CanRestore(TerminalOutput))
                        TerminalOutput.Focus();
                }, DispatcherPriority.Input);
        }
        if (e.NewValue is true)
            Dispatcher.InvokeAsync(MoveCaretToEnd, DispatcherPriority.Input);
    }

    /// <summary>只在用户确定提交时获取口令，先清空控件，再交由当前会话发送。</summary>
    /// <param name="sender">提交按钮或密码框。</param>
    /// <param name="e">点击或回车事件。</param>
    async void SendPassword(object sender, RoutedEventArgs e)
    {
        if (!SudoInput.IsVisible || DataContext is not TerminalViewModel { SudoPrompt: true } terminal) return;
        string password = SudoInput.Password;
        SudoInput.Password = "";
        await terminal.SubmitPasswordAsync(password);
        if (DataContext == terminal && terminal.SudoPrompt) MoveCaretToEnd();
    }

    /// <summary>点击历史或发送按钮后，等待按钮命令完成本次输入更新再恢复键盘焦点。</summary>
    /// <param name="sender">命令行按钮。</param>
    /// <param name="e">按钮点击事件。</param>
    void FocusCommandLine(object sender, RoutedEventArgs e) =>
        Dispatcher.InvokeAsync(MoveCaretToEnd, DispatcherPriority.Input);

    /// <summary>安装草稿从目录和文件名开始显示，其他输入定位到命令末尾。</summary>
    void MoveCaretToEnd()
    {
        if (InputNotice.IsVisible)
        {
            if (MenuFocus.CanRestore(InputNotice))
                InputNotice.Focus();
            return;
        }
        TextBox input = SudoInput.IsVisible ? SudoInput : TerminalInput;
        if (MenuFocus.CanRestore(input) && input.Focus())
            input.CaretIndex = input == TerminalInput && DataContext is TerminalViewModel { Installer: not null }
                ? 0 : input.Text.Length;
    }

    /// <summary>键盘和工具栏共用命令，选中文字时保留文本框原生的复制快捷键。</summary>
    /// <param name="sender">命令台视图。</param>
    /// <param name="e">当前键盘输入。</param>
    void HandleTerminalKey(object sender, KeyEventArgs e)
    {
        if (QuickPane.IsKeyboardFocusWithin) return;
        ICommand? command;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            if ((TerminalInput.IsKeyboardFocusWithin && TerminalInput.SelectionLength > 0) ||
                (TerminalOutput.IsKeyboardFocusWithin && TerminalOutput.SelectionLength > 0))
                return;
            command = InterruptButton.Command;
        }
        else if (e.OriginalSource == SudoInput && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!e.IsRepeat) SendPassword(SudoInput, e);
            return;
        }
        else if (TerminalInput.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.None)
        {
            command = e.Key switch
            {
                Key.Enter => SendButton.Command,
                Key.Up => PreviousButton.Command,
                Key.Down => NextButton.Command,
                _ => null
            };
        }
        else
            return;

        if (command is null)
            return;
        e.Handled = true;
        if (e.IsRepeat && e.Key is Key.Enter or Key.C || !command.CanExecute(null))
            return;
        command.Execute(null);
        if (e.Key is Key.Up or Key.Down)
            MoveCaretToEnd();
    }

    /// <summary>仅响应用户滚动，忽略替换文本或调整窗口尺寸引起的滚动范围变化。</summary>
    /// <param name="sender">输出框。</param>
    /// <param name="e">滚动位置与视口大小变化。</param>
    void HandleOutputScroll(object sender, ScrollChangedEventArgs e)
    {
        if (scrollPending || e.VerticalChange == 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
            return;
        readingOffset = e.VerticalOffset;
        followOutput = e.ExtentHeight - e.ViewportHeight - readingOffset <= 1;
    }

    /// <summary>仅同步当前终端的输出和显示属性。</summary>
    /// <param name="sender">会话视图模型。</param>
    /// <param name="e">终端画面变化。</param>
    private void HandleOutputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(DataContext, sender)) UpdateOutput();
    }

    /// <summary>不可见期间暂停排版，重新显示时读取最新画面。向上翻阅时保留阅读位置。</summary>
    private void UpdateOutput()
    {
        var frame = (DataContext as TerminalViewModel)?.Frame ?? TerminalFrame.Empty;
        if (!IsVisible && frame.Text.Length > 0) return;
        colorizer.Display(frame);
        if (frame.Text.Length == 0)
        {
            followOutput = true;
            readingOffset = 0;
        }
        if (scrollPending || !IsVisible)
            return;
        scrollPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            scrollPending = false;
            if (!IsVisible)
                return;
            if (TerminalOutput.SelectionLength > 0) return;
            if (followOutput)
                TerminalOutput.ScrollToEnd();
            else
                TerminalOutput.ScrollToVerticalOffset(readingOffset);
        }, DispatcherPriority.Loaded);
    }
}
