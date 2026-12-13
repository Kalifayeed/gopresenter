using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;

namespace GoPresenter.Views;

/// <summary>Playback-state animation; intentionally not an audio level meter.</summary>
public sealed class VinylDeck : FrameworkElement
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private long _last;
    private readonly RotateTransform _rotation = new();
    private DrawingGroup? _platter, _label;
    private Size _drawingSize;
    private Color _accent = Colors.DeepSkyBlue;
    private bool _spinning;
    public bool Spinning { get => _spinning; set { if(_spinning == value) return; _spinning = value; UpdateTimer(); } }
    public Color Accent { get => _accent; set { if(_accent == value) return; _accent=value; _platter=_label=null; InvalidateVisual(); } }
    public VinylDeck()
    {
        Height = 100; Margin = new Thickness(0, 0, 0, 6);
        _timer.Tick += (_, _) => {
            long now = Stopwatch.GetTimestamp();
            _rotation.Angle = (_rotation.Angle + Stopwatch.GetElapsedTime(_last, now).TotalSeconds * 200) % 360; InvalidateVisual();
            _last = now;
        };
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_,_) => UpdateTimer();
    }
    private void UpdateTimer()
    {
        if (_spinning && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation)
        {
            _last = Stopwatch.GetTimestamp();
            _timer.Start();
        }
        else _timer.Stop();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if(ActualWidth < 4 || ActualHeight < 4) return;
        var center=new Point(ActualWidth/2,ActualHeight/2); double r=Math.Min(ActualWidth,ActualHeight)/2-3;
        if(_platter==null || _label==null || _drawingSize!=RenderSize)
        {
            _drawingSize=RenderSize; _platter=new DrawingGroup(); _label=new DrawingGroup();
            using(var pen=_platter.Open())
            {
                pen.DrawEllipse(new LinearGradientBrush(Colors.LightSlateGray,Color.FromRgb(25,33,45),90),new Pen(Brushes.Black,2),center,r,r);
                pen.DrawEllipse(new SolidColorBrush(Color.FromRgb(8,11,16)),new Pen(new SolidColorBrush(_accent),1),center,r-4,r-4);
                for(double ring=r-9;ring>r*.38;ring-=3)
                    pen.DrawEllipse(null,new Pen(new SolidColorBrush(Color.FromRgb(46,50,60)),.65),center,ring,ring);
                pen.DrawEllipse(null,new Pen(new SolidColorBrush(Color.FromArgb(80,255,255,255)),1),center,r*.73,r*.73);
            }
            using(var pen=_label.Open())
            {
                pen.DrawEllipse(new LinearGradientBrush(Colors.White,_accent,90),new Pen(Brushes.Black,1),center,r*.34,r*.34);
                pen.DrawLine(new Pen(Brushes.Black,2),new Point(center.X,center.Y-r*.29),new Point(center.X,center.Y-r*.15));
                pen.DrawEllipse(Brushes.Black,new Pen(Brushes.Silver,1),center,3,3);
            }
            _platter.Freeze(); _label.Freeze(); _rotation.CenterX=center.X; _rotation.CenterY=center.Y;
        }
        dc.DrawDrawing(_platter); dc.PushTransform(_rotation); dc.DrawDrawing(_label); dc.Pop();
    }
}
