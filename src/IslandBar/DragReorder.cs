using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace IslandBar
{
    /// <summary>
    /// 按住左鍵拖曳換順序（跟 Windows 工作列上的圖示一樣）：按住的那個跟著游標走，旁邊的讓開，放開就定位。
    /// 移動幾個像素以上才算拖曳，所以單純點一下還是原本的點擊。
    /// </summary>
    internal sealed class DragReorder
    {
        private readonly Panel _panel;
        private readonly bool _horizontal;
        private readonly Func<FrameworkElement, DependencyObject, bool> _canStart;
        private readonly Func<FrameworkElement, bool> _movable;
        private readonly Action<int, int> _drop;
        private readonly Action _ended;

        private FrameworkElement _item;
        private double _start;
        private bool _active;
        private int _from, _to;
        private List<(FrameworkElement el, Rect slot, TranslateTransform move)> _slots;

        /// <param name="canStart">（按到的那一項, 實際按到的元件）可不可以從這裡開始拖；null＝整項都可以</param>
        /// <param name="movable">哪些項目可以動；null＝全部。不能動的要排在後面</param>
        /// <param name="drop">放開時換了位置：（原本第幾個, 現在第幾個），只算可以動的</param>
        /// <param name="ended">拖曳結束（不管有沒有換位置）</param>
        public DragReorder(Panel panel, bool horizontal, Action<int, int> drop, Action ended = null,
                           Func<FrameworkElement, DependencyObject, bool> canStart = null, Func<FrameworkElement, bool> movable = null)
        {
            _panel = panel;
            _horizontal = horizontal;
            _drop = drop;
            _ended = ended;
            _canStart = canStart ?? ((_, _) => true);
            _movable = movable ?? (_ => true);
            panel.PreviewMouseLeftButtonDown += OnDown;
            panel.PreviewMouseMove += OnMove;
            panel.PreviewMouseLeftButtonUp += OnUp;
            panel.LostMouseCapture += (s, e) => { if (ReferenceEquals(e.OriginalSource, _panel)) Cancel("滑鼠被別的視窗拿走"); };
        }

        /// <summary>按著或正在拖：這時候不要重排畫面</summary>
        public bool Busy => _item != null;
        /// <summary>正在拖的那一項</summary>
        public FrameworkElement Dragging => _active ? _item : null;

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (_item != null) Cancel("又按了一次");
            _down = e.GetPosition(_panel);
            var hit = e.OriginalSource as DependencyObject;
            var el = _panel.Children.OfType<FrameworkElement>().FirstOrDefault(c => _movable(c) && Within(hit, c));
            if (el == null || !_canStart(el, hit)) return;
            // SubTree：裡面的小按鈕（上一首、播放）照樣點得到，游標跑到外面時也還收得到移動
            if (!Mouse.Capture(_panel, CaptureMode.SubTree)) { LastCancel = "抓不到滑鼠"; return; }
            _item = el;
            _start = Along(_down);
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_item == null) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                // 放開的瞬間手還在動：Windows 會先送一個「已經沒按著」的移動，緊接著才是放開。
                // 這裡不能當成中斷（不然放開會變成點擊），等放開那一下再結算；真的一直沒等到才取消
                var item = _item;
                _panel.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (ReferenceEquals(item, _item)) Cancel("沒收到放開"); }));
                return;
            }
            if (Follow(e.GetPosition(_panel))) e.Handled = true;
        }

        /// <summary>游標到這裡了：按住的跟過去，旁邊的讓開。回傳是不是在拖（還沒超過門檻＝只是按著）</summary>
        private bool Follow(Point p)
        {
            double delta = Along(p) - _start;
            if (!_active)
            {
                if (Math.Abs(delta) < Threshold) return false;
                if (!Begin()) { Cancel("畫面剛重排"); return false; }
            }
            // 不拖出這一條的頭尾
            var mine = _slots[_from].slot;
            double min = Lead(_slots[0].slot) - Lead(mine);
            double max = Lead(_slots[^1].slot) + Size(_slots[^1].slot) - Lead(mine) - Size(mine);
            delta = Math.Clamp(delta, Math.Min(0, min), Math.Max(0, max));
            Set(_slots[_from].move, delta);
            int to = Target(_slots.Select(s => Size(s.slot)).ToList(), _from, delta);
            if (to != _to)
            {
                _to = to;
                for (int i = 0; i < _slots.Count; i++)
                    if (i != _from) Slide(_slots[i].move, Shift(i, _from, _to) * Size(mine));
            }
            return true;
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_item == null)
            {
                // 拖到一半被打斷：放開時不要當成點擊
                if (Math.Abs(Along(e.GetPosition(_panel)) - Along(_down)) >= Threshold) e.Handled = true;
                return;
            }
            Follow(e.GetPosition(_panel));   // 以放開的位置為準
            if (_item == null) { e.Handled = true; return; }
            bool active = _active;
            int from = _from, to = _to;
            Reset();
            if (!active) return;      // 只是點一下
            e.Handled = true;         // 拖完放開不算點擊
            if (from != to) _drop(from, to);
            _ended?.Invoke();
        }

        /// <summary>上一次為什麼中斷（自動測試、查問題用）</summary>
        internal string LastCancel = "";
        private Point _down;
        private static double Threshold => Math.Max(4, SystemParameters.MinimumHorizontalDragDistance);

        public void Cancel(string why = "")
        {
            if (_item == null) return;
            LastCancel = why + (_active ? "（拖曳中）" : "（剛按下）");
            bool active = _active;
            Reset();
            if (active) _ended?.Invoke();
        }

        private bool Begin()
        {
            _slots = _panel.Children.OfType<FrameworkElement>().Where(_movable)
                .Select(c => (c, LayoutInformation.GetLayoutSlot(c), new TranslateTransform())).ToList();
            _from = _to = _slots.FindIndex(s => ReferenceEquals(s.el, _item));
            if (_from < 0) return false;
            foreach (var s in _slots)
            {
                s.el.RenderTransform = s.move;
                s.el.IsHitTestVisible = false;   // 經過別的項目時不要變色、不要跳出說明
            }
            Panel.SetZIndex(_item, 10);
            _item.Opacity = 0.85;
            _active = true;
            return true;
        }

        private void Reset()
        {
            var slots = _slots;
            var item = _item;
            bool active = _active;
            _item = null; _slots = null; _active = false;
            if (active)
            {
                foreach (var s in slots) { s.el.RenderTransform = Transform.Identity; s.el.IsHitTestVisible = true; }
                item.ClearValue(Panel.ZIndexProperty);
                item.ClearValue(UIElement.OpacityProperty);
            }
            if (ReferenceEquals(Mouse.Captured, _panel)) _panel.ReleaseMouseCapture();
        }

        /// <summary>拖了 delta 之後應該排在第幾個：邊緣超過鄰居的一半就換過去</summary>
        internal static int Target(IReadOnlyList<double> sizes, int from, double delta)
        {
            int to = from, dir = delta >= 0 ? 1 : -1;
            double passed = 0, dist = Math.Abs(delta);
            for (int i = from + dir; i >= 0 && i < sizes.Count; i += dir)
            {
                if (dist <= passed + sizes[i] / 2) break;
                to = i;
                passed += sizes[i];
            }
            return to;
        }

        /// <summary>第 i 個要往哪邊讓：-1 往前、1 往後、0 不動</summary>
        internal static int Shift(int i, int from, int to) => i > from && i <= to ? -1 : i < from && i >= to ? 1 : 0;

        private double Along(Point p) => _horizontal ? p.X : p.Y;
        private double Lead(Rect r) => _horizontal ? r.X : r.Y;
        private double Size(Rect r) => _horizontal ? r.Width : r.Height;
        private void Set(TranslateTransform t, double v) { if (_horizontal) t.X = v; else t.Y = v; }
        private void Slide(TranslateTransform t, double v) =>
            t.BeginAnimation(_horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty,
                new DoubleAnimation(v, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        private static bool Within(DependencyObject d, DependencyObject ancestor)
        {
            while (d != null && !ReferenceEquals(d, ancestor))
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d != null;
        }
    }
}
