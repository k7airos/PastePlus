using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Presentation;
using Windows.UI;
using L = PastePlus.Core.Presentation.ClotheslineLayout;

namespace PastePlus.App.Views;

/// <summary>
/// 晾衣架上的一格，对应 mac 版 ClotheslineSlotView + ClotheslineHangingCard + ClotheslineFastener：
/// 使用按 <c>(ThemeStyle, PaletteId, Selected, DpiBucket)</c> 预烘焙的共享悬挂件位图，卡片以挂点为轴、
/// 随视口悬链弧线平移并微倾（通过 <see cref="CompositeTransform"/> 零重排更新），入场/悬停/选中/横滚停稳余摆
/// 由 Composition <see cref="SpringScalarAnimation"/> 驱动。
/// </summary>
internal sealed class ClotheslineSlot : IDisposable
{
    /// <summary>组的原点是横杆中线：悬挂件和卡片绕它摆动。</summary>
    private const double GroupTop = ClotheslineHardware.RodCenterY;

    private readonly Palette _palette;
    private double _scale;
    private int _scaleBucket;
    private readonly CompositeTransform _catenaryTransform;
    private readonly Visual _group;
    private readonly Image _fastener;
    private readonly PointerEventHandler _onPointerEntered;
    private readonly PointerEventHandler _onPointerExited;
    private readonly PointerEventHandler _onPointerPressed;
    private readonly PointerEventHandler _onPointerReleased;
    private readonly PointerEventHandler _onPointerCaptureLost;
    private readonly uint _seed;
    private readonly bool _animate;
    private double _railSoftness;
    private double _restingAngle;
    private double _catenarySagY;
    private double _catenaryTiltDeg;
    private double _pressOffsetY;
    private UiTimer? _introTimer;
    private bool _settled;
    private bool _hover;
    private bool _pressed;
    private bool _selected;
    private bool _checked;
    private bool _scrollKickActive;
    /// <summary>移除节点后的指针事件不能重新启动动画。</summary>
    private bool _disposed;

    public ClotheslineSlot(
        IPanelCard card,
        Palette palette,
        bool playIntro,
        bool animate,
        Color? stackTint = null,
        double railSoftness = 0.25,
        double scale = 1.0)
    {
        Card = card;
        _palette = palette;
        _animate = animate;
        _scale = double.IsFinite(scale) && scale > 0 ? scale : 1.0;
        _scaleBucket = ClotheslineFastenerRasterizer.DpiBucket(_scale);
        _seed = L.Seed(card.Id);
        _railSoftness = ClotheslineRailSoftness.Clamped(railSoftness);
        _restingAngle = ClotheslineRailSoftness.RestingAngle(_seed, _railSoftness);

        var hangDrop = ClotheslineHardware.HangDropOffset(palette.Style);
        var cardOffset = L.RodThickness * 0.5 + L.HangGap + hangDrop;
        var groupHeight = cardOffset + L.CardHeight;

        card.Element.Margin = new Thickness(0, cardOffset, 0, 0);
        card.Element.VerticalAlignment = VerticalAlignment.Top;

        _fastener = new Image
        {
            Width = ClotheslineHardware.FastenerBitmapWidthDip,
            Height = ClotheslineHardware.FastenerBitmapHeightDip,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(
                -ClotheslineHardware.FastenerShadowBleed,
                -(ClotheslineHardware.FastenerOverhang + ClotheslineHardware.FastenerShadowBleed),
                -ClotheslineHardware.FastenerShadowBleed,
                0),
            IsHitTestVisible = false,
        };

        var group = new Grid
        {
            Width = L.CardWidth,
            Height = groupHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (stackTint is { } tint)
        {
            AddStackSheets(group, palette, tint, cardOffset);
        }
        group.Children.Add(card.Element);
        group.Children.Add(_fastener);

        // 外层承载视口悬链下垂偏移与 0.90 切线倾角（滚动每帧仅改 CompositeTransform，零布局重排）；
        // 内层 group 承载 Composition 弹簧旋转与缩放，两者在挂点正交叠加、互不打断。
        _catenaryTransform = new CompositeTransform
        {
            CenterX = L.CardWidth * 0.5,
            CenterY = 0,
        };
        var catenaryHost = new Grid
        {
            Width = L.CardWidth,
            Height = groupHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, GroupTop, 0, 0),
            RenderTransform = _catenaryTransform,
        };
        catenaryHost.Children.Add(group);

        Element = new Grid { Width = L.CardPitch, Height = ClotheslineHardware.CatenaryRailHeight };
        Element.Children.Add(catenaryHost);

        _group = ElementCompositionPreview.GetElementVisual(group);
        _group.CenterPoint = new Vector3((float)(L.CardWidth * 0.5), 0, 0);

        _onPointerEntered = (_, _) => SetHover(true);
        _onPointerExited = (_, _) => { SetPressed(false); SetHover(false); };
        _onPointerPressed = (_, _) => SetPressed(true);
        _onPointerReleased = (_, _) => SetPressed(false);
        _onPointerCaptureLost = (_, _) => SetPressed(false);

        card.Element.PointerEntered += _onPointerEntered;
        card.Element.PointerExited += _onPointerExited;
        card.Element.PointerPressed += _onPointerPressed;
        card.Element.PointerReleased += _onPointerReleased;
        card.Element.PointerCaptureLost += _onPointerCaptureLost;

        Paint();
        if (playIntro) PlayIntro();
        else
        {
            _settled = true;
            _group.RotationAngleInDegrees = (float)TargetAngle;
        }
    }

    public IPanelCard Card { get; }

    public Grid Element { get; }

    /// <summary>由记录 ID 派生的稳定种子，供横向滚动惯性余摆生成错落差异。</summary>
    public uint Seed => _seed;

    /// <summary>
    /// 入场：先偏到一侧，按种子错开一小段时间后晃回静止角度，整排卡片先后落下。
    /// 面板重开时复用已有的格子，也从这里重新播放一次。
    /// </summary>
    public void PlayIntro()
    {
        if (_disposed) return;
        _introTimer?.Dispose();
        _introTimer = null;
        _scrollKickActive = false;
        // 面板收起时指针可能还停在卡片上（收不到 PointerExited），复用前清掉悬停 / 按下状态。
        if (_hover || _pressed)
        {
            _hover = false;
            _pressed = false;
            _pressOffsetY = 0;
            ApplyCatenaryTransform();
            Scale();
        }
        if (!_animate)
        {
            _settled = true;
            _group.RotationAngleInDegrees = (float)TargetAngle;
            return;
        }
        _settled = false;
        _group.StopAnimation("RotationAngleInDegrees");
        _group.RotationAngleInDegrees = (float)(_restingAngle + ClotheslineRailSoftness.IntroKick(_seed, _railSoftness));
        _introTimer = new UiTimer(DispatcherQueue.GetForCurrentThread(), L.IntroDelay(_seed), () =>
        {
            _introTimer?.Dispose();
            _introTimer = null;
            _settled = true;
            var (response, damping) = ClotheslineRailSoftness.IntroSpring(_railSoftness);
            Rotate(TargetAngle, response, damping);
        });
        _introTimer.Start();
    }

    /// <summary>更新当前主题形态的晾衣杆软硬度，同步调整静止微偏角与按压下沉感。</summary>
    public void SetRailSoftness(double softness)
    {
        if (_disposed) return;
        var next = ClotheslineRailSoftness.Clamped(softness);
        if (Math.Abs(next - _railSoftness) < 1e-4) return;
        _railSoftness = next;
        _restingAngle = ClotheslineRailSoftness.RestingAngle(_seed, _railSoftness);
        _pressOffsetY = _pressed ? _railSoftness * 2.5 : 0;
        ApplyCatenaryTransform();
        if (_settled)
        {
            var (response, damping) = ClotheslineRailSoftness.SwingSpring(_railSoftness);
            Rotate(TargetAngle, response, damping);
        }
    }

    /// <summary>仅更新可视区卡片的悬链下垂位移与倾角（纯 Transform，不触发任何布局重排）。</summary>
    public void UpdateCatenary(double sagY, double tiltDegrees)
    {
        if (_disposed) return;
        _catenarySagY = double.IsFinite(sagY) ? sagY : 0;
        _catenaryTiltDeg = double.IsFinite(tiltDegrees) ? tiltDegrees : 0;
        ApplyCatenaryTransform();
    }

    /// <summary>
    /// 横向滚动减速停稳时向卡片注入带种子差异的惯性余摆冲量（度），
    /// 通过 Composition <see cref="SpringScalarAnimation"/> 的初速度自然甩出并阻尼落定。
    /// </summary>
    public void ApplyScrollSwingKick(double kickDegrees)
    {
        if (_disposed || !_animate || !_settled || !double.IsFinite(kickDegrees) || Math.Abs(kickDegrees) < 0.05)
        {
            return;
        }
        var clampedKick = Math.Clamp(
            kickDegrees,
            -ClotheslineRailSoftness.MaxScrollSwingKickDegrees,
            ClotheslineRailSoftness.MaxScrollSwingKickDegrees);
        var (response, damping) = ClotheslineRailSoftness.ScrollSettleSpring(_railSoftness);
        var omega = 2.0 * Math.PI / Math.Max(0.12, response);
        // 欠阻尼弹簧由初速度产生的峰值位移 Δθ ≈ v0 / ωn * exp(-ζ*acos(ζ)/sqrt(1-ζ²))，ζ∈[0.4,0.5] 时系数约 0.56。
        var initialVelocity = clampedKick * omega / 0.56;

        _scrollKickActive = true;
        var spring = _group.Compositor.CreateSpringScalarAnimation();
        spring.FinalValue = (float)TargetAngle;
        spring.DampingRatio = (float)damping;
        spring.Period = SpringPeriod(response);
        spring.InitialVelocity = (float)initialVelocity;
        _group.StartAnimation("RotationAngleInDegrees", spring);
    }

    /// <summary>新一轮横向滚动开始时收住上一轮残余余摆。</summary>
    public void CancelScrollSwingKick()
    {
        if (_disposed || !_scrollKickActive || !_settled) return;
        _scrollKickActive = false;
        if (!_animate)
        {
            _group.RotationAngleInDegrees = (float)TargetAngle;
            return;
        }
        Rotate(TargetAngle, response: 0.16, damping: 0.92);
    }

    /// <summary>跨不同 DPI 显示器复用面板时同步刷新共享悬挂件位图清晰度。</summary>
    public void RefreshScale(double scale)
    {
        if (_disposed || !double.IsFinite(scale) || scale <= 0) return;
        var nextBucket = ClotheslineFastenerRasterizer.DpiBucket(scale);
        if (nextBucket == _scaleBucket) return;
        _scale = scale;
        _scaleBucket = nextBucket;
        Paint();
    }

    public void SetSelected(bool selected)
    {
        if (_disposed || _selected == selected) return;
        _selected = selected;
        Card.SetSelected(selected);
        Paint();
        var (response, damping) = ClotheslineRailSoftness.SwingSpring(_railSoftness);
        Rotate(TargetAngle, response, damping);
    }

    public void SetChecked(bool isChecked)
    {
        if (_disposed || _checked == isChecked) return;
        _checked = isChecked;
        Paint();
    }

    /// <summary>拖拽中被拎起的卡片变淡，表示它正在被拖走。</summary>
    public void SetLifted(bool lifted) => Element.Opacity = lifted ? 0.35 : 1;

    /// <summary>拖拽等场景下指针可能离开窗口而收不到 PointerExited，主动清除悬停和按下态并恢复角度与缩放。</summary>
    public void ClearPointerState()
    {
        if (_disposed || (!_hover && !_pressed)) return;
        _hover = false;
        _pressed = false;
        _pressOffsetY = 0;
        ApplyCatenaryTransform();
        if (_settled)
        {
            var (response, damping) = ClotheslineRailSoftness.SwingSpring(_railSoftness);
            Rotate(TargetAngle, response, damping);
        }
        Scale();
    }

    /// <summary>用户点了卡片：入场摆动立刻收住，临界阻尼，很快停稳且不回弹。</summary>
    public void CutIntro()
    {
        if (_disposed || _settled) return;
        _introTimer?.Dispose();
        _introTimer = null;
        _settled = true;
        Rotate(TargetAngle, response: 0.2, damping: 1);
    }

    /// <summary>悬停和选中时卡片摆正，其余时候保持各自的随性角度；入场还没落定时保持偏转。</summary>
    private double TargetAngle => !_settled ? _restingAngle + ClotheslineRailSoftness.IntroKick(_seed, _railSoftness)
        : _hover || _selected ? _restingAngle * 0.15
        : _restingAngle;

    /// <summary>移出可视树前退订入场回调与指针事件、停止合成动画并释放共享位图引用。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Card.Element.PointerEntered -= _onPointerEntered;
        Card.Element.PointerExited -= _onPointerExited;
        Card.Element.PointerPressed -= _onPointerPressed;
        Card.Element.PointerReleased -= _onPointerReleased;
        Card.Element.PointerCaptureLost -= _onPointerCaptureLost;
        _introTimer?.Dispose();
        _introTimer = null;
        _scrollKickActive = false;
        _fastener.Source = null;
        _group.StopAnimation("RotationAngleInDegrees");
        _group.StopAnimation("Scale");
    }

    private void ApplyCatenaryTransform()
    {
        if (_disposed) return;
        var targetY = _catenarySagY + _pressOffsetY;
        if (Math.Abs(_catenaryTransform.TranslateY - targetY) >= 0.01)
        {
            _catenaryTransform.TranslateY = targetY;
        }
        if (Math.Abs(_catenaryTransform.Rotation - _catenaryTiltDeg) >= 0.01)
        {
            _catenaryTransform.Rotation = _catenaryTiltDeg;
        }
    }

    private void SetHover(bool hover)
    {
        if (_disposed || _hover == hover) return;
        _hover = hover;
        if (!_settled) return;
        var (response, damping) = ClotheslineRailSoftness.SwingSpring(_railSoftness);
        Rotate(TargetAngle, response, damping);
        Scale();
    }

    private void SetPressed(bool pressed)
    {
        if (_disposed || _pressed == pressed) return;
        _pressed = pressed;
        _pressOffsetY = _pressed ? _railSoftness * 2.5 : 0;
        ApplyCatenaryTransform();
        Scale();
    }

    private void Paint()
    {
        if (_disposed) return;
        var active = _selected || _checked;
        _fastener.Source = ClotheslineHardwareRenderer.GetFastenerBitmap(_palette, active, _scale);
        // 与 mac 不同：晾衣架卡片不画阴影。透明分层窗口里合成阴影会画成深色矩形块，
        // 之前的不透明窗口里又会被窗口边界截断（用户反馈）；卡片本身有描边，选中靠悬挂件高亮和强调色描边区分。
    }

    /// <summary>收藏夹卡片后面错开露出的两张纸（无阴影，与晾衣架透明窗口规则一致）。</summary>
    private static void AddStackSheets(Grid group, Palette palette, Color tint, double cardOffset)
    {
        Border Sheet(double width, double tx, double ty, float angleDeg, double borderOpacity)
        {
            var sheet = new Border
            {
                Width = width,
                Height = L.CardHeight,
                Margin = new Thickness(0, cardOffset, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(palette.HangingCardCorner),
                Background = Palette.CardSurfaceBrush(palette, selected: false),
                BorderBrush = Palette.Brush(tint, borderOpacity),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            var visual = ElementCompositionPreview.GetElementVisual(sheet);
            visual.CenterPoint = new Vector3((float)(width / 2), 0, 0);
            visual.Offset = new Vector3((float)tx, (float)ty, 0);
            visual.RotationAngleInDegrees = angleDeg;
            return sheet;
        }
        group.Children.Add(Sheet(L.CardWidth - 14, 7, 8, 3f, 0.35));
        group.Children.Add(Sheet(L.CardWidth - 6, -4, 4, -2f, 0.50));
    }

    private void Rotate(double angle, double response, double damping)
    {
        if (_disposed) return;
        _scrollKickActive = false;
        if (!_animate)
        {
            _group.RotationAngleInDegrees = (float)angle;
            return;
        }
        var spring = _group.Compositor.CreateSpringScalarAnimation();
        spring.FinalValue = (float)angle;
        spring.DampingRatio = (float)damping;
        spring.Period = SpringPeriod(response);
        _group.StartAnimation("RotationAngleInDegrees", spring);
    }

    private void Scale()
    {
        if (_disposed) return;
        var scale = (float)(_pressed ? 0.985 : _hover ? 1.04 : 1);
        if (!_animate)
        {
            _group.Scale = new Vector3(scale, scale, 1);
            return;
        }
        var spring = _group.Compositor.CreateSpringVector3Animation();
        spring.FinalValue = new Vector3(scale, scale, 1);
        spring.DampingRatio = 0.72f;
        spring.Period = SpringPeriod(0.26);
        _group.StartAnimation("Scale", spring);
    }

    /// <summary>SwiftUI 的 response 是无阻尼振荡一周的时间；Composition 弹簧的 Period 对应角频率的倒数。</summary>
    private static TimeSpan SpringPeriod(double response) => TimeSpan.FromSeconds(response / (2 * Math.PI));
}
