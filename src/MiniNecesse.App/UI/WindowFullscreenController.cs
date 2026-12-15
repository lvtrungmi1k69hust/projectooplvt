using System;
using System.Drawing;
using System.Windows.Forms;

namespace MiniNecesse.App.UI;

/// <summary>
/// Manages borderless fullscreen toggling and clean windowed-bounds restoration across all
/// WinForms presentation forms without duplicating window-state transitions.
/// </summary>
public sealed class WindowFullscreenController
{
    private const long WM_KEYDOWN_PREV_STATE_MASK = 1L << 30;

    private readonly Form _form;
    private readonly Action? _onBeforeTransition;
    private readonly Action? _onAfterTransition;

    private bool _isFullscreen;
    private FormBorderStyle _savedBorderStyle;
    private FormWindowState _savedWindowState;
    private Rectangle _savedBounds;
    private bool _savedMaximizeBox;

    /// <summary>Gets whether the attached form is currently in borderless fullscreen mode.</summary>
    public bool IsFullscreen => _isFullscreen;

    /// <summary>Initializes a new instance of the <see cref="WindowFullscreenController"/> class.</summary>
    public WindowFullscreenController(
        Form form,
        Action? onBeforeTransition = null,
        Action? onAfterTransition = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        _form = form;
        _onBeforeTransition = onBeforeTransition;
        _onAfterTransition = onAfterTransition;
        CaptureWindowedBaseline();
    }

    /// <summary>Toggles between borderless fullscreen and the restored windowed state.</summary>
    public bool Toggle()
    {
        Apply(!_isFullscreen);
        return _isFullscreen;
    }

    /// <summary>Applies the requested fullscreen state idempotently.</summary>
    public bool Apply(bool fullscreen)
    {
        if (_form.IsDisposed || _form.Disposing || _isFullscreen == fullscreen)
        {
            return false;
        }

        Screen targetScreen = Screen.FromControl(_form);
        _onBeforeTransition?.Invoke();
        _form.SuspendLayout();
        try
        {
            if (fullscreen)
            {
                CaptureWindowedBaseline(targetScreen);
                if (_form.WindowState != FormWindowState.Normal)
                {
                    _form.WindowState = FormWindowState.Normal;
                }

                _form.MaximizeBox = true;
                _form.FormBorderStyle = FormBorderStyle.None;
                _form.Bounds = targetScreen.Bounds;
                _form.WindowState = FormWindowState.Maximized;
                _isFullscreen = true;
            }
            else
            {
                if (_form.WindowState != FormWindowState.Normal)
                {
                    _form.WindowState = FormWindowState.Normal;
                }

                _form.FormBorderStyle = _savedBorderStyle;
                _form.MaximizeBox = _savedMaximizeBox;

                if (_savedBounds.Width > 0 && _savedBounds.Height > 0)
                {
                    _form.Bounds = _savedBounds;
                }

                if (_savedWindowState == FormWindowState.Maximized)
                {
                    _form.WindowState = FormWindowState.Maximized;
                }

                _isFullscreen = false;
            }
        }
        finally
        {
            _form.ResumeLayout(true);
        }

        _onAfterTransition?.Invoke();
        return true;
    }

    /// <summary>
    /// Determines whether an incoming WinForms command key corresponds to a single
    /// non-repeating press of the configured fullscreen shortcut.
    /// </summary>
    public static bool IsFullscreenHotkey(Form form, ref Message msg, Keys keyData, Keys configuredKey)
    {
        if (configuredKey == Keys.None || keyData != configuredKey)
        {
            return false;
        }

        // Ignore held-key auto-repeats so holding F11 does not flicker fullscreen on/off.
        bool isRepeat = ((long)msg.LParam & WM_KEYDOWN_PREV_STATE_MASK) != 0;
        if (isRepeat)
        {
            return false;
        }

        bool isFunctionKey = configuredKey >= Keys.F1 && configuredKey <= Keys.F24;
        if (!isFunctionKey && form.ActiveControl is TextBoxBase)
        {
            return false;
        }

        return true;
    }

    private void CaptureWindowedBaseline(Screen? targetScreen = null)
    {
        _savedBorderStyle = _form.FormBorderStyle;
        _savedWindowState = _form.WindowState == FormWindowState.Minimized
            ? FormWindowState.Normal
            : _form.WindowState;
        _savedMaximizeBox = _form.MaximizeBox;

        Rectangle candidate = _form.WindowState == FormWindowState.Normal
            ? _form.Bounds
            : _form.RestoreBounds;

        if (candidate.Width <= 0 || candidate.Height <= 0)
        {
            candidate = new Rectangle(Point.Empty, _form.Size);
        }

        if (_form.StartPosition is FormStartPosition.CenterScreen or FormStartPosition.CenterParent && !_form.Visible)
        {
            Screen screen = targetScreen ?? Screen.FromControl(_form);
            Rectangle workArea = screen.WorkingArea;
            int w = Math.Max(candidate.Width, _form.Width);
            int h = Math.Max(candidate.Height, _form.Height);
            candidate = new Rectangle(
                workArea.Left + Math.Max(0, (workArea.Width - w) / 2),
                workArea.Top + Math.Max(0, (workArea.Height - h) / 2),
                w,
                h);
        }

        _savedBounds = candidate;
    }
}
