using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Theme {
    public static readonly string[] Names = { "Dark", "Light", "Slate blue", "Forest", "Crimson", "Amber", "Neon cyan", "High contrast" };
    // Colors in order: window, list, buttons and boxes, accent, text
    static readonly string[] Presets = {
        "0E0E10 151518 202024 8B5CF6 ECE9F5", "F2F2F6 FFFFFF E3E2EA 8B5CF6 1D1B24",
        "0F141B 161D27 232E3D 3B82F6 E6EDF7", "0D130F 141D16 1F2D23 2F9E5B E4F0E7",
        "120C0D 1B1213 2C1D1F D9364C F5E8E9", "12100B 1B1811 2B261A F0A020 F5EEDD",
        "07090D 0E131A 1A2430 12D6DF E8FBFF", "000000 000000 222222 FFD500 FFFFFF" };
    static Color[] colors = Parse(Presets[0]);
    public static string Name = "Dark", Custom = "";
    public static Color Back { get { return colors[0]; } }
    public static Color Card { get { return colors[1]; } }
    public static Color Field { get { return colors[2]; } }
    public static Color Accent { get { return colors[3]; } }
    public static Color Fore { get { return colors[4]; } }
    public static bool Light { get { return IsLight(Back); } }

    static bool IsLight(Color c) { return c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 140; }
    public static Color On(Color c) { return IsLight(c) ? Color.Black : Color.White; }
    static Color Mix(Color a, Color b, double t) {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
    static Color[] Parse(string text) {
        var parts = text.Split(' ');
        var result = new Color[5];
        for (int i = 0; i < 5; i++) result[i] = ColorTranslator.FromHtml("#" + parts[i]);
        return result;
    }

    // name is a preset or "Custom"; custom holds your own five colors
    public static void Set(string name, string custom) {
        Name = name; Custom = custom;
        int i = Array.IndexOf(Names, name);
        try { colors = Parse(name == "Custom" ? custom : Presets[i]); }
        catch (Exception) { Name = "Dark"; colors = Parse(Presets[0]); }
    }

    public static void RecolorAll() {
        foreach (Form f in Application.OpenForms) Recolor(f);
    }

    // Make your own theme: click a color to change it. Cancel puts the old colors back.
    public static void Edit(Form owner) {
        string name = Name, custom = Custom;
        string[] parts = { "Window", "List", "Buttons and boxes", "Accent", "Text" };
        using (var f = new Form { Text = "My theme", ClientSize = new Size(360, 244), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = owner.Font;
            f.Icon = owner.Icon;
            var swatches = new Button[5];
            Action show = () => {
                for (int i = 0; i < 5; i++) { swatches[i].BackColor = colors[i]; swatches[i].ForeColor = On(colors[i]); }
            };
            for (int i = 0; i < 5; i++) {
                int part = i;
                f.Controls.Add(new Label { Text = parts[i], Left = 12, Top = 17 + i * 36, AutoSize = true });
                swatches[i] = new Button { Text = "Change", Left = 180, Top = 10 + i * 36, Width = 165, Height = 30, FlatStyle = FlatStyle.Flat };
                swatches[i].Click += (s, e) => {
                    string beforeName = Name, beforeCustom = Custom;
                    Action<Color> preview = color => {
                        var next = (Color[])colors.Clone();
                        next[part] = color;
                        var hex = new string[5];
                        for (int k = 0; k < 5; k++) hex[k] = next[k].R.ToString("X2") + next[k].G.ToString("X2") + next[k].B.ToString("X2");
                        Set("Custom", string.Join(" ", hex));
                        show(); RecolorAll();
                    };
                    if (ColorPicker.Pick(f, parts[part], colors[part], preview)) return;
                    Set(beforeName, beforeCustom); // cancelled
                    show(); RecolorAll();
                };
                f.Controls.Add(swatches[i]);
            }
            var ok = new RoundButton { Text = "OK", Left = 255, Top = 198, Width = 90, Height = 34, DialogResult = DialogResult.OK };
            var cancel = new RoundButton { Text = "Cancel", Left = 155, Top = 198, Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
            f.Controls.Add(ok); f.Controls.Add(cancel);
            f.AcceptButton = ok; f.CancelButton = cancel;
            Apply(f);
            show();
            f.ResumeLayout(false); f.PerformLayout();
            if (f.ShowDialog(owner) == DialogResult.OK) return;
        }
        Set(name, custom);
        RecolorAll();
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    public static GraphicsPath Round(Rectangle r, int d) {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    // Windows draws scrollbars and drop-downs itself, so it has to be told which look to use
    static void Native(Control c) {
        if (!c.IsHandleCreated) return;
        var name = c is ComboBox ? (Light ? "CFD" : "DarkMode_CFD") : (Light ? "Explorer" : "DarkMode_Explorer");
        SetWindowTheme(c.Handle, name, null);
    }
    static void Follow(Control c) {
        Native(c);
        c.HandleCreated += (s, e) => Native(c);
    }

    static void TitleBar(Form f) {
        int dark = Light ? 0 : 1, caption = ColorTranslator.ToWin32(Back);
        DwmSetWindowAttribute(f.Handle, 20, ref dark, 4);    // dark or light title bar
        DwmSetWindowAttribute(f.Handle, 35, ref caption, 4); // title bar color (Windows 11)
    }

    public static void Apply(Form f) {
        f.BackColor = Back; f.ForeColor = Fore; f.Padding = new Padding(10);
        f.HandleCreated += (s, e) => TitleBar(f);
        float scale; using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiY / 96f;
        foreach (Control c in f.Controls) Style(c, scale);
    }

    // Changes the colors of a window that is already styled, after Light is switched
    public static void Recolor(Form f) {
        f.BackColor = Back; f.ForeColor = Fore;
        if (f.IsHandleCreated) TitleBar(f);
        foreach (Control c in f.Controls) Colors(c);
        f.Invalidate(true);
    }

    static void Colors(Control c) {
        var grid = c as DataGridView; var tree = c as TreeView;
        if (c is FlowLayoutPanel || (c.GetType() == typeof(Panel) && c.HasChildren)) {
            c.BackColor = Back;
            foreach (Control child in c.Controls) Colors(child);
        } else if (grid != null) {
            grid.BackgroundColor = Card; grid.GridColor = Field;
            var head = grid.ColumnHeadersDefaultCellStyle;
            head.BackColor = head.SelectionBackColor = Field;
            head.ForeColor = head.SelectionForeColor = Mix(Fore, Field, 0.4);
            var cell = grid.DefaultCellStyle;
            cell.BackColor = Card; cell.ForeColor = Fore;
            cell.SelectionBackColor = Mix(Card, Accent, 0.35);
            cell.SelectionForeColor = Light ? Fore : Color.White;
            foreach (Control bar in grid.Controls) Native(bar);
        } else if (tree != null) {
            tree.BackColor = Card; tree.ForeColor = Fore; Native(tree);
        } else if (c is ComboBox || c is TextBox) {
            c.BackColor = Field; c.ForeColor = Fore;
            if (c is ComboBox) Native(c);
        } else if (c is Panel) {
            c.BackColor = Back; // the bar between two sections
        } else if (c is Label || c is CheckBox) {
            c.BackColor = Color.Transparent;
        }
    }

    // Windows always draws list headers light, so they are painted here. The last column fills the width.
    static void List(ListView list) {
        list.BorderStyle = BorderStyle.None;
        list.OwnerDraw = true;
        // Windows writes hovered and selected rows in black, so whole rows are painted here.
        // Hovering raises only DrawItem, so both events paint the full row.
        list.DrawItem += (s, e) => Row(list, e.Item, e.Graphics);
        list.DrawSubItem += (s, e) => Row(list, e.Item, e.Graphics);
        typeof(ListView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(list, true, null);
        list.DrawColumnHeader += (s, e) => {
            using (var b = new SolidBrush(Field)) e.Graphics.FillRectangle(b, e.Bounds);
            var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, r, Fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
        bool sizing = false;
        EventHandler fill = (s, e) => {
            if (sizing || !list.IsHandleCreated || list.Columns.Count == 0) return;
            sizing = true;
            list.Columns[list.Columns.Count - 1].Width = -2;
            sizing = false;
        };
        list.HandleCreated += fill; list.Resize += fill; list.ClientSizeChanged += fill;
        Follow(list); // dark scrollbars
    }

    static void Row(ListView list, ListViewItem item, Graphics g) {
        bool picked = item.Selected && (list.Focused || !list.HideSelection);
        var row = item.Bounds;
        using (var b = new SolidBrush(picked ? Mix(Card, Accent, 0.35) : Card)) g.FillRectangle(b, row);
        var text = picked && !Light ? Color.White : Fore;
        int x = row.X;
        for (int i = 0; i < list.Columns.Count; i++) {
            int width = list.Columns[i].Width;
            if (i < item.SubItems.Count)
                TextRenderer.DrawText(g, item.SubItems[i].Text, list.Font, new Rectangle(x + 4, row.Y, width - 6, row.Height), text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            x += width;
        }
    }

    static void Style(Control c, float scale) {
        var panel = c as FlowLayoutPanel; var grid = c as DataGridView; var combo = c as ComboBox; var text = c as TextBox;
        // A plain panel holding other controls, such as the Strings view
        if (c.GetType() == typeof(Panel) && c.HasChildren) {
            c.BackColor = Back;
            foreach (Control child in c.Controls) Style(child, scale);
            return;
        }
        if (panel != null) {
            panel.Padding = new Padding(0, 4, 0, 4);
            panel.BackColor = Back;
            foreach (Control child in panel.Controls) Style(child, scale);
            return;
        }
        Colors(c);
        if (grid != null) {
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = (int)(36 * scale);
            grid.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
            foreach (Control bar in grid.Controls) Follow(bar);
            grid.Resize += (s, e) => {
                if (grid.Width < 30 || grid.Height < 30) return;
                using (var p = Round(new Rectangle(0, 0, grid.Width, grid.Height), (int)(8 * scale))) grid.Region = new Region(p);
            };
        } else if (c is ListView) {
            List((ListView)c);
        } else if (c is TreeView) {
            Follow(c);
        } else if (combo != null) {
            combo.FlatStyle = FlatStyle.Standard;
            combo.Margin = new Padding(6, 8, 6, 3); Follow(combo);
        } else if (text != null) {
            text.BorderStyle = BorderStyle.FixedSingle;
            if (text.Parent is FlowLayoutPanel) { text.Margin = new Padding(4, 8, 4, 3); text.Width = (int)(115 * scale); }
        } else if (c is Label || c is CheckBox) {
            if (c.Parent is FlowLayoutPanel) c.Margin = new Padding(8, 11, 3, 3);
        }
    }
}

// A flat color area the mouse can click and drag on
class PickArea : Control {
    public PickArea() { DoubleBuffered = true; Cursor = Cursors.Cross; }
}

static class ColorPicker {
    static Color FromHsv(double h, double s, double v) {
        Func<int, int> channel = n => {
            double k = (n + h / 60) % 6;
            return (int)Math.Round(255 * (v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))));
        };
        return Color.FromArgb(channel(5), channel(3), channel(1));
    }
    static double Limit(double x) { return Math.Max(0, Math.Min(1, x)); }
    static void Marker(Graphics g, float x, float y, float size) {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var dark = new Pen(Color.Black, 4)) g.DrawEllipse(dark, x - size / 2, y - size / 2, size, size);
        using (var light = new Pen(Color.White, 2)) g.DrawEllipse(light, x - size / 2, y - size / 2, size, size);
    }

    // preview is called as the color changes; returns false if cancelled
    public static bool Pick(Form owner, string title, Color start, Action<Color> preview) {
        double h = 0, s = 0, v = 0;
        Action<Color> read = c => {
            int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
            h = c.GetHue(); s = max == 0 ? 0 : (max - min) / (double)max; v = max / 255.0;
        };
        read(start);
        using (var f = new Form { Text = title, ClientSize = new Size(300, 362), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false }) {
            f.SuspendLayout();
            f.AutoScaleDimensions = new SizeF(96F, 96F); f.AutoScaleMode = AutoScaleMode.Dpi; f.Font = owner.Font; f.Icon = owner.Icon;
            var square = new PickArea { Left = 12, Top = 12, Width = 276, Height = 180 };
            var bar = new PickArea { Left = 12, Top = 204, Width = 276, Height = 20 };
            var sample = new PickArea { Left = 12, Top = 236, Width = 60, Height = 30, Cursor = Cursors.Default };
            var box = new TextBox { Left = 84, Top = 239, Width = 100, MaxLength = 7 };
            bool writing = false;
            Action refresh = () => {
                var c = FromHsv(h, s, v);
                sample.BackColor = c;
                writing = true; box.Text = "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); writing = false;
                square.Invalidate(); bar.Invalidate();
            };
            square.Paint += (o, e) => {
                var r = square.ClientRectangle;
                using (var across = new LinearGradientBrush(r, Color.White, FromHsv(h, 1, 1), 0f)) e.Graphics.FillRectangle(across, r);
                using (var down = new LinearGradientBrush(r, Color.Transparent, Color.Black, 90f)) e.Graphics.FillRectangle(down, r);
                Marker(e.Graphics, (float)(s * (r.Width - 1)), (float)((1 - v) * (r.Height - 1)), r.Height / 14f);
            };
            bar.Paint += (o, e) => {
                var r = bar.ClientRectangle;
                using (var rainbow = new LinearGradientBrush(r, Color.Red, Color.Red, 0f)) {
                    var blend = new ColorBlend(7);
                    for (int i = 0; i < 7; i++) { blend.Colors[i] = FromHsv(i * 60 % 360, 1, 1); blend.Positions[i] = i / 6f; }
                    rainbow.InterpolationColors = blend;
                    e.Graphics.FillRectangle(rainbow, r);
                }
                float size = r.Height - 5;
                Marker(e.Graphics, (float)(size / 2 + 2 + h / 360 * (r.Width - size - 4)), r.Height / 2f, size);
            };
            MouseEventHandler onSquare = (o, e) => {
                if (e.Button != MouseButtons.Left) return;
                s = Limit(e.X / (double)(square.Width - 1)); v = 1 - Limit(e.Y / (double)(square.Height - 1)); refresh();
            };
            MouseEventHandler onBar = (o, e) => {
                if (e.Button != MouseButtons.Left) return;
                h = 359.9 * Limit(e.X / (double)(bar.Width - 1)); refresh();
            };
            square.MouseDown += onSquare; square.MouseMove += onSquare;
            bar.MouseDown += onBar; bar.MouseMove += onBar;
            // the app repaints when the mouse is let go, so dragging stays smooth
            square.MouseUp += (o, e) => preview(FromHsv(h, s, v));
            bar.MouseUp += (o, e) => preview(FromHsv(h, s, v));
            box.TextChanged += (o, e) => {
                int rgb;
                var text = box.Text.Trim().TrimStart('#');
                if (writing || text.Length != 6 || !int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out rgb)) return;
                var c = Color.FromArgb(255, Color.FromArgb(rgb));
                read(c); sample.BackColor = c; square.Invalidate(); bar.Invalidate(); preview(c);
            };
            f.Controls.Add(square); f.Controls.Add(bar); f.Controls.Add(sample); f.Controls.Add(box);
            string[] quick = { "EF4444", "F97316", "F59E0B", "22C55E", "06B6D4", "3B82F6", "8B5CF6", "EC4899", "FFFFFF", "111114" };
            for (int i = 0; i < quick.Length; i++) {
                var c = ColorTranslator.FromHtml("#" + quick[i]);
                var dot = new Button { Left = 12 + i * 28, Top = 278, Width = 24, Height = 24, FlatStyle = FlatStyle.Flat, BackColor = c };
                dot.Click += (o, e) => { read(c); refresh(); preview(c); };
                f.Controls.Add(dot);
            }
            var ok = new RoundButton { Text = "OK", Left = 198, Top = 316, Width = 90, Height = 34, DialogResult = DialogResult.OK };
            var cancel = new RoundButton { Text = "Cancel", Left = 98, Top = 316, Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
            f.Controls.Add(ok); f.Controls.Add(cancel);
            f.AcceptButton = ok; f.CancelButton = cancel;
            Theme.Apply(f);
            refresh();
            f.ResumeLayout(false); f.PerformLayout();
            return f.ShowDialog(owner) == DialogResult.OK;
        }
    }
}

class RoundButton : Button {
    bool hover;
    public RoundButton() { BackColor = Color.Transparent; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; Padding = new Padding(2, 1, 2, 1); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e) {
        OnPaintBackground(e);
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        if (r.Width < 2 || r.Height < 2) return;
        bool main = Text == "Build mod" || Text == "Save";
        var fill = main ? Theme.Accent : Theme.Field;
        if (hover) fill = Theme.Light && !main ? Color.FromArgb(211, 208, 224) : ControlPaint.Light(fill, 0.2f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Theme.Round(r, Math.Max(2, r.Height / 4)))
        using (var b = new SolidBrush(fill))
        using (var pen = new Pen(Focused ? Theme.Accent : fill)) {
            e.Graphics.FillPath(b, p); e.Graphics.DrawPath(pen, p);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, main ? Theme.On(Theme.Accent) : Theme.Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
