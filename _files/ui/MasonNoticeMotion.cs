using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mason.Common {
  internal static class NoticeMotion {
    // Match the candidate popup's entrance in MasonCandidateMotion.h.
    internal const double StartOpacity = .4, StartScale = .9, PeakScale = 1.1;
    internal static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(200.0 * 160 / 300);

    internal static void Reset(UIElement panel, ScaleTransform scale) {
      panel.BeginAnimation(UIElement.OpacityProperty, null);
      scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
      scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    internal static void Enter(UIElement panel, ScaleTransform scale,
                               double fromOpacity = StartOpacity, double fromScale = StartScale) {
      var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
      var fade = new DoubleAnimation(fromOpacity, 1, FadeDuration) {
        EasingFunction = ease, FillBehavior = FillBehavior.Stop
      };
      var size = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
      size.KeyFrames.Add(new DiscreteDoubleKeyFrame(fromScale, KeyTime.FromTimeSpan(TimeSpan.Zero)));
      size.KeyFrames.Add(new EasingDoubleKeyFrame(PeakScale, KeyTime.FromTimeSpan(FadeDuration), ease));
      size.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(EnterDuration), ease));
      panel.BeginAnimation(UIElement.OpacityProperty, fade);
      scale.BeginAnimation(ScaleTransform.ScaleXProperty, size);
      scale.BeginAnimation(ScaleTransform.ScaleYProperty, size);
    }

    internal static void Leave(UIElement panel, ScaleTransform scale, Action completed) {
      var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
      var fade = new DoubleAnimation(panel.Opacity, 0, FadeDuration) { EasingFunction = ease };
      var size = new DoubleAnimation(scale.ScaleX, StartScale, FadeDuration) { EasingFunction = ease };
      fade.Completed += delegate { completed(); };
      panel.BeginAnimation(UIElement.OpacityProperty, fade);
      scale.BeginAnimation(ScaleTransform.ScaleXProperty, size);
      scale.BeginAnimation(ScaleTransform.ScaleYProperty, size);
    }
  }
}
