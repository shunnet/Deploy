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

    /// <summary>在进入命令台或会话就绪时定位输入框。</summary>
    public TerminalPanel()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(TerminalInput, CheckPaste);
        TerminalInput.IsVisibleChanged += HandleInputState;
        TerminalInput.IsEnabledChanged += HandleInputState;
    }

    /// <summary>拒绝多行、控制字符或会被输入框截断的粘贴，避免发送半条命令。</summary>
    /// <param name="sender">命令输入框。</param>
    /// <param name="e">当前粘贴操作。</param>
    void CheckPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || text.Any(char.IsControl) ||
            text.Length > TerminalInput.MaxLength - TerminalInput.Text.Length + TerminalInput.SelectionLength)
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
        if (e.NewValue is true && TerminalInput.IsVisible && TerminalInput.IsEnabled)
            Dispatcher.InvokeAsync(MoveCaretToEnd, DispatcherPriority.Input);
    }

    /// <summary>点击历史或发送按钮后，等待按钮命令完成本次输入更新再恢复键盘焦点。</summary>
    /// <param name="sender">命令行按钮。</param>
    /// <param name="e">按钮点击事件。</param>
    void FocusCommandLine(object sender, RoutedEventArgs e) =>
        Dispatcher.InvokeAsync(MoveCaretToEnd, DispatcherPriority.Input);

    /// <summary>将光标放到命令末尾，切换到其他页面时取消定位。</summary>
    void MoveCaretToEnd()
    {
        if (TerminalInput.IsVisible && TerminalInput.IsEnabled && TerminalInput.Focus())
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
    }

    /// <summary>键盘和工具栏共用命令，选中文字时保留文本框原生的复制快捷键。</summary>
    /// <param name="sender">命令台视图。</param>
    /// <param name="e">当前键盘输入。</param>
    void HandleTerminalKey(object sender, KeyEventArgs e)
    {
        ICommand? command;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            if ((TerminalInput.IsKeyboardFocusWithin && TerminalInput.SelectionLength > 0) ||
                (TerminalOutput.IsKeyboardFocusWithin && TerminalOutput.SelectionLength > 0))
                return;
            command = InterruptButton.Command;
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

    /// <summary>合并同一帧内的输出更新。停留在底部时自动跟随，向上翻阅时保留阅读位置。</summary>
    /// <param name="sender">只读输出框。</param>
    /// <param name="e">输出文本变化。</param>
    void HandleOutputChanged(object sender, TextChangedEventArgs e)
    {
        if (TerminalOutput.Text.Length == 0)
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
            if (followOutput)
                TerminalOutput.ScrollToEnd();
            else
                TerminalOutput.ScrollToVerticalOffset(readingOffset);
        }, DispatcherPriority.Loaded);
    }
}
