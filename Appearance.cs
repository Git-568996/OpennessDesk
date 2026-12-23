using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Surface = System.Windows.Forms.Panel;

namespace OpennessDesk
{
    internal static class Appearance
    {
        internal static readonly Color Canvas = Color.FromArgb(246, 246, 248);
        internal static readonly Color Ink = Color.FromArgb(29, 29, 31);
        internal static readonly Color Muted = Color.FromArgb(100, 101, 110);
        internal static readonly Color Accent = Color.FromArgb(0, 108, 230);
        internal static readonly Color Warning = Color.FromArgb(194, 51, 41);
        internal static readonly Color Success = Color.FromArgb(21, 130, 76);
        internal static readonly Color Caution = Color.FromArgb(172, 96, 6);
        internal static readonly Color Line = Color.FromArgb(225, 225, 230);
        private static readonly Color Border = Color.FromArgb(208, 209, 216);
        private static readonly Color FocusRing = Color.FromArgb(88, 161, 255);
        private static readonly Color Rail = Color.FromArgb(232, 235, 242);
        private static readonly Color Disabled = Color.FromArgb(145, 146, 155);

        internal static readonly Font Body = new Font("Microsoft YaHei UI", 9.75f);
        internal static readonly Font Strong = new Font(Body, FontStyle.Bold);
        internal static readonly Font Heading = new Font(Body.FontFamily, 16, FontStyle.Bold);
        internal static readonly Font StatusFont = new Font(Body.FontFamily, 13, FontStyle.Bold);
        private static readonly Font Section = new Font(Body.FontFamily, 9, FontStyle.Bold);
        private static readonly Font Brand = new Font("Segoe UI", 11.5f, FontStyle.Bold);

        private static void Round(Graphics g, RectangleF box, float radius, Color fill, Color stroke, float width = 1)
        {
            float d = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
            if (d <= 0) return;
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(stroke, width))
            {
                path.AddArc(box.Left, box.Top, d, d, 180, 90);
                path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
                path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }

        private static void Caption(Graphics g, string text, Font font, Rectangle area, Color color, bool center = false)
        {
            TextRenderer.DrawText(g, text, font, area, color, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | (center ? TextFormatFlags.HorizontalCenter : 0));
        }

        // Keep native controls for tab order, accessibility, text selection and password handling.
        private sealed class Frame : TableLayoutPanel
        {
            internal bool Input;
            internal Frame()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = Color.White;
                Dock = DockStyle.Top;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                ColumnCount = 1;
                ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Padding = new Padding(18, 12, 18, 12);
                Margin = new Padding(0, 0, 0, 14);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent?.BackColor ?? Canvas);
                bool focused = Input && ContainsFocus;
                Round(e.Graphics, new RectangleF(1, 1, Width - 3, Height - 3), Input ? 7 : 13,
                    BackColor, focused ? FocusRing : Input ? Border : Line, focused ? 2 : 1);
            }
        }

        internal static TableLayoutPanel Card() => new Frame();

        internal enum Symbol { Plug, Pending, ShieldCheck, ShieldAlert, Check, Error, Info }

        internal sealed class StatusIcon : Control
        {
            private Symbol symbol;
            internal StatusIcon(int size)
            {
                Size = new Size(size, size);
                DoubleBuffered = ResizeRedraw = true;
                TabStop = false;
                AccessibleRole = AccessibleRole.Graphic;
            }

            internal void Display(Symbol shape, Color color, string description)
            {
                symbol = shape;
                ForeColor = color;
                AccessibleName = description;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(Width / 48f, Height / 48f);
                bool small = symbol == Symbol.Info || symbol == Symbol.Check || symbol == Symbol.Error;
                using (var brush = new SolidBrush(small ? ForeColor : Color.FromArgb(24, ForeColor)))
                    g.FillEllipse(brush, 1, 1, 46, 46);
                using (var p = new Pen(small ? Color.White : ForeColor, small ? 4f : 2.5f)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    switch (symbol)
                    {
                        case Symbol.Plug:
                            g.TranslateTransform(24, 24);
                            g.RotateTransform(40);
                            g.DrawLine(p, -4, -13, -4, -6);
                            g.DrawLine(p, 4, -13, 4, -6);
                            g.DrawLine(p, -10, -6, 10, -6);
                            g.DrawLine(p, -8, -6, -8, 0);
                            g.DrawLine(p, 8, -6, 8, 0);
                            g.DrawArc(p, -8, -8, 16, 16, 0, 180);
                            g.DrawLine(p, 0, 8, 0, 14);
                            break;
                        case Symbol.Pending:
                            g.DrawArc(p, 13, 13, 22, 22, 225, 280);
                            g.DrawLines(p, new[] { new Point(13, 13), new Point(13, 20), new Point(20, 20) });
                            break;
                        case Symbol.ShieldCheck:
                        case Symbol.ShieldAlert:
                            g.DrawLines(p, new[] { new Point(14, 24), new Point(14, 16), new Point(24, 12), new Point(34, 16), new Point(34, 24) });
                            g.DrawBezier(p, 14, 24, 14, 30, 19, 34, 24, 36);
                            g.DrawBezier(p, 34, 24, 34, 30, 29, 34, 24, 36);
                            if (symbol == Symbol.ShieldCheck)
                                g.DrawLines(p, new[] { new Point(19, 24), new Point(23, 28), new Point(29, 21) });
                            else
                            {
                                g.DrawLine(p, 24, 19, 24, 24);
                                g.DrawLine(p, 24, 28, 24, 28.3f);
                            }
                            break;
                        case Symbol.Check:
                            g.DrawLines(p, new[] { new Point(13, 24), new Point(21, 32), new Point(35, 16) });
                            break;
                        case Symbol.Error:
                            g.DrawLine(p, 16, 16, 32, 32);
                            g.DrawLine(p, 32, 16, 16, 32);
                            break;
                        case Symbol.Info:
                            g.DrawLine(p, 24, 22, 24, 35);
                            g.FillEllipse(Brushes.White, 21, 11, 6, 6);
                            break;
                    }
                }
            }
        }

        internal static Label Notice(string text)
        {
            var note = new Label { AutoSize = true, ForeColor = Warning, Text = text, UseMnemonic = false,
                Margin = new Padding(0, 4, 0, 6), Padding = new Padding(23, 0, 0, 0) };
            note.Paint += (s, e) => {
                int size = note.Font.Height - 4;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(note.ForeColor, 1.5f)) e.Graphics.DrawEllipse(pen, 2, 3, size, size);
                Caption(e.Graphics, "!", Strong, new Rectangle(2, 1, size + 1, size + 4), note.ForeColor, true);
            };
            return note;
        }

        internal static Label StyleList(ListView list, string placeholder)
        {
            list.BorderStyle = BorderStyle.None;
            list.ForeColor = Ink;
            list.OwnerDraw = true;
            var spacing = new ImageList { ImageSize = new Size(1, Body.Height + 10) };
            list.SmallImageList = spacing;
            list.Disposed += (s, e) => spacing.Dispose();
            list.DrawColumnHeader += (s, e) => {
                using (var brush = new SolidBrush(Canvas)) e.Graphics.FillRectangle(brush, e.Bounds);
                Caption(e.Graphics, e.Header.Text, Section, Rectangle.Inflate(e.Bounds, -5, 0), Muted);
            };
            list.DrawSubItem += (s, e) => {
                bool selected = e.Item.Selected;
                Color bg = selected ? Color.FromArgb(225, 239, 255) : e.ItemIndex % 2 == 0 ? Color.White : Canvas;
                var bounds = e.Bounds;
                if (e.ColumnIndex == 0) bounds.Width = e.Header.Width;
                using (var brush = new SolidBrush(bg)) e.Graphics.FillRectangle(brush, bounds);
                Caption(e.Graphics, e.SubItem.Text, list.Font, Rectangle.Inflate(bounds, -5, 0), e.SubItem.ForeColor);
            };
            var empty = new Label { Text = placeholder, ForeColor = Muted, AutoSize = true };
            list.Controls.Add(empty);
            void Center(object sender, EventArgs e) => empty.Location = new Point((list.ClientSize.Width - empty.Width) / 2,
                Math.Max(30, (list.ClientSize.Height + spacing.ImageSize.Height - empty.Height) / 2));
            list.Resize += Center;
            empty.SizeChanged += Center;
            Center(null, EventArgs.Empty);
            return empty;
        }

        internal static Control Inset(Control control, bool fill = false)
        {
            var text = control as TextBox;
            bool edit = text != null && !text.ReadOnly;
            if (text != null) text.BorderStyle = BorderStyle.None;
            var frame = new Frame {
                Input = edit, Dock = fill ? DockStyle.Fill : DockStyle.Top, AutoSize = !fill,
                Padding = edit ? new Padding(10, 8, 10, 8) : new Padding(13, 10, 13, 10),
                Margin = Padding.Empty, BackColor = edit ? Color.FromArgb(251, 251, 253) : Color.White
            };
            control.Dock = frame.Dock;
            control.BackColor = frame.BackColor;
            control.Margin = Padding.Empty;
            frame.Controls.Add(control);
            if (edit)
            {
                text.GotFocus += (s, e) => frame.Invalidate();
                text.LostFocus += (s, e) => frame.Invalidate();
                frame.Click += (s, e) => text.Focus();
                frame.Cursor = Cursors.IBeam;
            }
            return frame;
        }

        internal static Button Command(string text, Color? fill = null) => new RoundedButton {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(88, 35), Padding = new Padding(11, 2, 11, 2),
            BackColor = fill ?? Color.White, ForeColor = fill.HasValue ? Color.White : Ink,
            FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 },
            Cursor = Cursors.Hand, UseVisualStyleBackColor = false
        };

        private sealed class RoundedButton : Button
        {
            private bool hover, pressed;
            protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); }
            protected override void OnMouseCaptureChanged(EventArgs e) { pressed = false; base.OnMouseCaptureChanged(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Canvas);
                bool primary = BackColor != Color.White;
                var fill = !Enabled ? Color.FromArgb(239, 239, 243) : !hover ? BackColor :
                    primary ? ControlPaint.Dark(BackColor, pressed ? .22f : .04f) : pressed ? Line : Canvas;
                bool focus = Focused && ShowFocusCues;
                Round(g, new RectangleF(1, 1, Width - 3, Height - 3), 8, fill,
                    focus ? FocusRing : primary || !Enabled ? fill : Border, focus ? 2 : 1);
                Caption(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Disabled, true);
            }
        }

        internal sealed class Selector : ComboBox
        {
            internal Selector()
            {
                DropDownStyle = ComboBoxStyle.DropDownList;
                DrawMode = DrawMode.OwnerDrawFixed;
                ItemHeight = Body.Height + 11;
                Width = 152;
                IntegralHeight = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnDrawItem(DrawItemEventArgs e)
            {
                if (e.Index < 0 || e.Index >= Items.Count) return;
                e.DrawBackground();
                var area = Rectangle.Inflate(e.Bounds, -6, 0);
                Caption(e.Graphics, GetItemText(Items[e.Index]), Font, area, e.ForeColor);
                e.DrawFocusRectangle();
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Canvas);
                Round(g, new RectangleF(1, 1, Width - 3, Height - 3), 8, Enabled ? Color.White : Canvas,
                    Focused ? FocusRing : Border, Focused ? 2 : 1);
                Caption(g, Text, Font, new Rectangle(9, 0, Width - 40, Height), Enabled ? Ink : Disabled);
                int x = Width - 18, y = Height / 2;
                Color tile = Enabled ? Accent : Disabled;
                Round(g, new RectangleF(x - 9, y - 9, 18, 18), 5, tile, tile);
                using (var pen = new Pen(Color.White, 1.6f) { LineJoin = LineJoin.Round })
                {
                    foreach (int sign in new[] { -1, 1 })
                        g.DrawLines(pen, new[] { new Point(x - 3, y + sign * 2), new Point(x, y + sign * 5), new Point(x + 3, y + sign * 2) });
                }
            }
        }

        internal sealed class TrayRenderer : ToolStripProfessionalRenderer
        {
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                Round(e.Graphics, new RectangleF(5, 1, e.ToolStrip.ClientSize.Width - 11, e.Item.Height - 3), 6, Accent, Accent);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                var color = !e.Item.Enabled ? Disabled : e.Item.Selected ? Color.White : Ink;
                Caption(e.Graphics, e.Text, e.TextFont, new Rectangle(11, 0, e.ToolStrip.ClientSize.Width - 22, e.Item.Height), color);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }
        }

        // The pages still share a TabControl so tray shortcuts, Ctrl+Tab and visibility events stay in sync.
        internal sealed class Pages : TabControl
        {
            internal Pages()
            {
                Dock = DockStyle.Fill;
                SizeMode = TabSizeMode.Fixed;
                ItemSize = new Size(1, 1);
                TabStop = false;
            }
            public override Rectangle DisplayRectangle => ClientRectangle;
        }

        internal static Control Sidebar(Form form, TabControl tabs, Label heading)
        {
            var rail = new Surface { Dock = DockStyle.Left, BackColor = Rail, AutoScroll = true };
            var tips = new ToolTip();
            rail.Disposed += (s, e) => tips.Dispose();
            rail.Paint += (s, e) => {
                using (var line = new Pen(Color.FromArgb(215, 217, 225)))
                    e.Graphics.DrawLine(line, rail.Width - 1, 0, rail.Width - 1, rail.Height);
            };
            var brand = new Surface { Height = 44 };
            brand.Paint += (s, e) => {
                int h = brand.Height;
                if (form.Icon != null)
                    using (var logo = form.Icon.ToBitmap())
                    {
                        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        e.Graphics.DrawImage(logo, new Rectangle(2, 2, h - 5, h - 5));
                    }
                if (brand.Width <= h) return;
                int x = h + 4;
                Caption(e.Graphics, "OpennessDesk", Brand, new Rectangle(x, 0, brand.Width - x, h * 6 / 11), Ink);
                Caption(e.Graphics, "v" + Program.Version, Body, new Rectangle(x, h / 2, brand.Width - x, h / 2), Muted);
            };
            rail.Controls.Add(brand);
            foreach (TabPage page in tabs.TabPages)
            {
                int index = tabs.TabPages.IndexOf(page);
                string group = index == 0 ? "工作区" : index == 3 ? "现场管理" : index == 5 ? "系统" : null;
                if (group != null)
                {
                    rail.Controls.Add(new Label { Text = group, Font = Section, ForeColor = Muted, AutoSize = true });
                }
                var item = new NavItem(index) {
                    Text = page.Text, AccessibleName = page.Text,
                    FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 }, Cursor = Cursors.Hand,
                    AccessibleRole = AccessibleRole.PageTab, TabIndex = index
                };
                item.Click += (s, e) => tabs.SelectedTab = page;
                void Sync()
                {
                    item.TabStop = item.Current = tabs.SelectedTab == page;
                    if (item.Current) heading.Text = page.Text;
                    item.Invalidate();
                }
                tabs.SelectedIndexChanged += (s, e) => Sync();
                Sync();
                rail.Controls.Add(item);
            }
            int previousWidth = -1, previousHeight = -1;
            void Arrange()
            {
                if (form.WindowState == FormWindowState.Minimized) return;
                int Px(int value) => (int)Math.Round(brand.Height * value / 44.0);
                bool compact = form.ClientSize.Width < Px(940);
                int height = Px(form.ClientSize.Height < Px(700) ? 54 : 72);
                int width = Px(compact ? 72 : 210) + (form.ClientSize.Height < Px(compact ? 412 : 532) ? SystemInformation.VerticalScrollBarWidth : 0);
                if (width == previousWidth && height == previousHeight) return;
                previousWidth = width;
                previousHeight = height;
                rail.SuspendLayout();
                int top = compact ? 66 : 72;
                int offset = rail.AutoScrollPosition.Y;
                brand.Location = new Point(Px(compact ? 14 : 19), Px(compact ? 12 : 20) + offset);
                brand.Width = Px(compact ? 44 : 182);
                foreach (Control child in rail.Controls)
                {
                    if (child is Label label)
                    {
                        label.Visible = !compact;
                        label.Location = new Point(Px(24), Px(top + 20) + offset);
                        top += compact ? 8 : 46;
                    }
                    if (child is NavItem item)
                    {
                        item.Bounds = new Rectangle(Px(12), Px(top) + offset, Px(compact ? 48 : 185), Px(43));
                        tips.SetToolTip(item, compact ? item.Text : null);
                        top += 46;
                    }
                }
                rail.Width = width;
                int gutter = Px(compact ? 16 : 26);
                heading.Parent.Padding = new Padding(gutter, 0, gutter, 0);
                heading.Height = height;
                rail.ResumeLayout();
            }
            form.ClientSizeChanged += (s, e) => Arrange();
            form.Load += (s, e) => Arrange();
            Arrange();
            return rail;
        }

        private sealed class NavItem : Button
        {
            private readonly int index;
            private bool hover;
            internal bool Current;
            internal NavItem(int index) { this.index = index; }
            protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData != Keys.Up && keyData != Keys.Down) return base.ProcessCmdKey(ref msg, keyData);
                int next = (index + (keyData == Keys.Down ? 1 : -1) + Tiles.Length) % Tiles.Length;
                foreach (Control child in Parent.Controls)
                    if (child is NavItem item && item.index == next) { item.Focus(); item.PerformClick(); break; }
                return true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Rail);
                Color fill = Current ? Accent : hover ? Color.FromArgb(219, 223, 232) : Rail;
                bool focus = Focused && ShowFocusCues;
                Round(g, new RectangleF(1, 1, Width - 3, Height - 3), 9, fill, focus ? FocusRing : fill, focus ? 2 : 1);
                if (Width > Height * 2)
                    Caption(g, Text, Current ? Strong : Body, new Rectangle(Height + 3, 0, Width - Height - 7, Height), Current ? Color.White : Ink);
                g.ScaleTransform(Height / 43f, Height / 43f);
                DrawSymbol(g, index, Current);
            }
        }

        private static readonly Color[] Tiles = {
            Color.FromArgb(37, 174, 108), Color.FromArgb(0, 135, 250), Color.FromArgb(100, 91, 221),
            Color.FromArgb(0, 162, 183), Color.FromArgb(247, 135, 22), Color.FromArgb(163, 86, 215), Color.FromArgb(116, 126, 146)
        };

        // Small line symbols on a 24-point grid, independent of the Windows icon font version.
        private static void DrawSymbol(Graphics g, int index, bool active)
        {
            g.TranslateTransform(12, 9);
            var tile = active ? Color.FromArgb(53, 147, 255) : Tiles[index];
            Round(g, new RectangleF(0, 0, 24, 24), 6, tile, tile);
            using (var p = new Pen(Color.White, 1.65f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                switch (index)
                {
                    case 0:
                        g.DrawLines(p, new[] { new Point(4, 12), new Point(8, 12), new Point(10, 6), new Point(14, 18), new Point(16, 12), new Point(20, 12) });
                        break;
                    case 1:
                        g.DrawPolygon(p, new[] { new Point(5, 6), new Point(10, 6), new Point(12, 8), new Point(19, 8), new Point(19, 18), new Point(5, 18) });
                        g.DrawLine(p, 5, 10, 19, 10);
                        break;
                    case 2:
                        g.DrawPolygon(p, new[] { new Point(5, 8), new Point(12, 4), new Point(19, 8), new Point(19, 16), new Point(12, 20), new Point(5, 16) });
                        g.DrawLines(p, new[] { new Point(5, 8), new Point(12, 12), new Point(19, 8) });
                        g.DrawLine(p, 12, 12, 12, 20);
                        break;
                    case 3:
                        g.DrawRectangle(p, 9, 4, 6, 5);
                        g.DrawLine(p, 12, 9, 12, 12);
                        g.DrawLines(p, new[] { new Point(6, 15), new Point(6, 12), new Point(18, 12), new Point(18, 15) });
                        g.DrawRectangle(p, 4, 15, 4, 4);
                        g.DrawRectangle(p, 16, 15, 4, 4);
                        break;
                    case 4:
                        g.DrawArc(p, 8, 4, 8, 10, 180, 180);
                        g.DrawLine(p, 8, 9, 8, 11);
                        g.DrawLine(p, 16, 9, 16, 11);
                        g.DrawRectangle(p, 6, 11, 12, 8);
                        g.DrawLine(p, 12, 14, 12, 16);
                        break;
                    case 5:
                        foreach (int y in new[] { 7, 12, 17 })
                        {
                            g.FillEllipse(Brushes.White, 4, y - 1, 2.5f, 2.5f);
                            g.DrawLine(p, 9, y, 19, y);
                        }
                        break;
                    case 6:
                        g.DrawArc(p, 5, 5, 14, 14, 215, 285);
                        g.DrawLines(p, new[] { new Point(6, 5), new Point(6, 10), new Point(11, 10) });
                        break;
                }
            }
        }
    }
}
