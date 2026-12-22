using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HwCharge
{
    /// <summary>
    /// 统一非线性动效工具（Win11 Fluent 2 Fast-Out Slow-In + 克制微弹性）：
    /// - 全部仅驱动 GPU 合成属性（Translate / Scale / Opacity / SolidColorBrush.Color），零布局抖动
    /// - 严格遵循系统「动画效果」开关（PanelWindow.AnimationsAllowed）
    /// </summary>
    internal static class FluentAnim
    {
        public static IEasingFunction FastOutSlowIn
        {
            get { return new ExponentialEase { Exponent = 4.5, EasingMode = EasingMode.EaseOut }; }
        }

        public static IEasingFunction SpringSettle
        {
            get { return new BackEase { Amplitude = 0.20, EasingMode = EasingMode.EaseOut }; }
        }

        public static IEasingFunction SpringPop
        {
            get { return new BackEase { Amplitude = 0.42, EasingMode = EasingMode.EaseOut }; }
        }

        public static IEasingFunction CrispExit
        {
            get { return new CubicEase { EasingMode = EasingMode.EaseIn }; }
        }

        public static IEasingFunction SoftOut
        {
            get { return new CubicEase { EasingMode = EasingMode.EaseOut }; }
        }

        public static void SlideFadeIn(FrameworkElement el, double offsetX, double offsetY, int durationMs = 210, bool allowAnim = true)
        {
            if (el == null) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = 1.0;
                el.RenderTransform = null;
                return;
            }

            TranslateTransform tt = new TranslateTransform(offsetX, offsetY);
            el.RenderTransform = tt;
            el.Opacity = 0.0;

            IEasingFunction moveEase = FastOutSlowIn;
            IEasingFunction fadeEase = SoftOut;

            if (Math.Abs(offsetX) > 0.1)
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offsetX, 0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = moveEase });
            if (Math.Abs(offsetY) > 0.1)
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, 0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = moveEase });

            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(120, durationMs - 40))) { EasingFunction = fadeEase });
        }

        public static void FlyoutEnter(FrameworkElement el, bool allowAnim = true)
        {
            if (el == null) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = 1.0;
                el.RenderTransform = null;
                return;
            }

            ScaleTransform sc = new ScaleTransform(0.975, 0.975);
            TranslateTransform tt = new TranslateTransform(0, 14);
            TransformGroup grp = new TransformGroup();
            grp.Children.Add(sc);
            grp.Children.Add(tt);

            el.RenderTransformOrigin = new Point(0.5, 1.0);
            el.RenderTransform = grp;
            el.Opacity = 0.0;

            IEasingFunction ease = FastOutSlowIn;
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.975, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.975, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = SoftOut });
        }

        public static void ScaleBarX(FrameworkElement bar, bool allowAnim = true, int durationMs = 320, int delayMs = 0)
        {
            if (bar == null) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                bar.RenderTransform = null;
                return;
            }
            ScaleTransform sc = new ScaleTransform(0.0, 1.0);
            bar.RenderTransformOrigin = new Point(0.0, 0.5);
            bar.RenderTransform = sc;
            DoubleAnimation anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(durationMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = FastOutSlowIn
            };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        }

        public static void PopIn(FrameworkElement el, bool allowAnim = true, int durationMs = 200)
        {
            if (el == null) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                el.RenderTransform = null;
                el.Opacity = 1.0;
                return;
            }
            ScaleTransform sc = new ScaleTransform(0.4, 0.4);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            el.RenderTransform = sc;
            el.Opacity = 0.0;
            IEasingFunction pop = SpringPop;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = pop });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = pop });
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = SoftOut });
        }

        public static void AnimateOpacity(UIElement el, double to, int durationMs = 180, bool allowAnim = true)
        {
            if (el == null) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = to;
                return;
            }
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = SoftOut });
        }

        public static void AnimateBrushColor(SolidColorBrush brush, Color target, int durationMs = 230, bool allowAnim = true)
        {
            if (brush == null || brush.IsFrozen) return;
            if (!allowAnim || !PanelWindow.AnimationsAllowed)
            {
                brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                brush.Color = target;
                return;
            }
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = SoftOut });
        }

        /// <summary>
        /// 仅在用户实际点击拨动开关时触发非线性微弹性滑动；初始化与读回时瞬准显示零错位。
        /// </summary>
        public static void AttachSwitchSpring(System.Windows.Controls.CheckBox chk)
        {
            if (chk == null) return;
            chk.Click += delegate
            {
                if (!PanelWindow.AnimationsAllowed || chk.Template == null) return;
                FrameworkElement knobHost = chk.Template.FindName("knobHost", chk) as FrameworkElement;
                Border trackOn = chk.Template.FindName("trackOn", chk) as Border;
                bool isOn = chk.IsChecked == true;

                if (knobHost != null)
                {
                    TranslateTransform tx = knobHost.RenderTransform as TranslateTransform;
                    if (tx == null) { tx = new TranslateTransform(); knobHost.RenderTransform = tx; }
                    // Base Trigger 已将圆球切到目标侧，只需从对侧 (-18 / +18) 弹性滑回 0
                    double fromX = isOn ? -18.0 : 18.0;
                    tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0.0, TimeSpan.FromMilliseconds(210))
                    {
                        EasingFunction = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut }
                    });
                }

                if (trackOn != null)
                {
                    trackOn.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(isOn ? 0.0 : 1.0, isOn ? 1.0 : 0.0, TimeSpan.FromMilliseconds(170))
                    {
                        EasingFunction = SoftOut
                    });
                }
            };
        }
    }
}
