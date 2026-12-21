using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FollowRecorder.UI;

/// <summary>3, 2, 1 in the middle of the recorded monitor. Click or Esc cancels.</summary>
sealed class Countdown : Window
{
    private readonly TaskCompletionSource<bool> done = new(); private readonly TextBlock number; private readonly Border disc;

    private Countdown(System.Drawing.Rectangle monitor)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;
        number = new TextBlock { FontSize = 110, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        disc = new Border { Width = 200, Height = 200, CornerRadius = new CornerRadius(100), Background = Ui.Frozen(16, 22, 32, 225), Child = number, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform() };
        Content = disc; Cursor = Cursors.Hand;
        MouseDown += (_, _) => done.TrySetResult(false); KeyDown += (_, e) => { if (e.Key == Key.Escape) done.TrySetResult(false); };
        int s = 420; Ui.PlacePixels(this, new System.Drawing.Rectangle(monitor.X + (monitor.Width - s) / 2, monitor.Y + (monitor.Height - s) / 2, s, s));
        Ui.HideFromCapture(this);
    }

    public static async Task<bool> Run(System.Drawing.Rectangle monitor, int seconds, Task ready)
    {
        if (seconds <= 0) { await ready; return true; }
        var w = new Countdown(monitor); w.Show(); w.Activate();
        try
        {
            for (int i = seconds; i > 0; i--)
            {
                w.number.Text = i.ToString();
                var grow = new DoubleAnimation(1.25, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase() };
                w.disc.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, grow); w.disc.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                if (await Task.WhenAny(w.done.Task, Task.Delay(1000)) == w.done.Task) return false;
            }
            w.number.Text = "…"; await Task.WhenAny(ready, w.done.Task);
            if (!ready.IsCompleted) return false;
            await ready; return true;
        }
        finally { w.Close(); }
    }
}
