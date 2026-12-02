// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PcmHacking
{
    /// <summary>
    /// Draws a dashboard: round gauges and text readouts, positioned by the layout's fractional
    /// bounds so the arrangement holds at any size.
    /// </summary>
    /// <remarks>
    /// Owner-drawn rather than a control per gauge. A dashboard is a few dozen gauges refreshed
    /// many times a second; that many child controls each invalidating separately flickers and
    /// costs far more than one buffered paint.
    /// </remarks>
    public class DashboardView : Control
    {
        private DashboardLayout? layout;
        private readonly Dictionary<string, double> values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        public DashboardView()
        {
            // The gauges repaint continuously, so draw the whole surface off-screen.
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw,
                true);

            this.BackColor = AppTheme.PlotBackground;
        }

        /// <summary>Raised when the user asks to edit a gauge.</summary>
        public event EventHandler<GaugeLayout>? GaugeEditRequested;

        /// <summary>Raised when the user asks to choose a parameter for a gauge.</summary>
        public event EventHandler<GaugeLayout>? GaugeBindRequested;

        /// <summary>Raised when a gauge is bound to a parameter, or unbound.</summary>
        public event EventHandler<GaugeLayout>? GaugeBindingChanged;

        /// <summary>
        /// Raised after the view has added or removed a gauge, so the owner can save the change and
        /// work out which parameters are still needed.
        /// </summary>
        public event EventHandler? LayoutEdited;

        /// <summary>The dashboard being drawn. Named to avoid hiding Control.Layout, which is an event.</summary>
        public DashboardLayout? Dashboard
        {
            get => this.layout;
            set
            {
                this.layout = value;
                this.Invalidate();
            }
        }

        /// <summary>
        /// Supply the latest readings, keyed by parameter id. Gauges with no binding, or whose
        /// parameter is absent from the row, show no value.
        /// </summary>
        public void SetValues(IEnumerable<LogRowElement> row)
        {
            this.values.Clear();
            if (row != null)
            {
                foreach (LogRowElement element in row)
                {
                    this.values[element.ParameterId] = element.ValueAsNumber;
                }
            }

            this.Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if (e.Button != MouseButtons.Right || this.layout == null)
            {
                return;
            }

            GaugeLayout? gauge = this.HitTest(e.Location);
            if (gauge == null)
            {
                this.ShowEmptySpaceMenu(e.Location);
                return;
            }

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Edit " + gauge.Title + "...", null, (s, a) => this.GaugeEditRequested?.Invoke(this, gauge));
            menu.Items.Add(new ToolStripSeparator());

            // The owner offers the choice, not this view: it knows which parameters the connected
            // PCM supports, which can be bound before anything has been logged.
            menu.Items.Add("Choose parameter...", null, (s, a) => this.GaugeBindRequested?.Invoke(this, gauge));

            if (gauge.IsBound)
            {
                menu.Items.Add("Unbind", null, (s, a) =>
                {
                    gauge.PidId = null;
                    this.Invalidate();
                    this.GaugeBindingChanged?.Invoke(this, gauge);
                });
            }

            menu.Items.Add(new ToolStripSeparator());

            // There is rarely spare room on a dashboard, so a new gauge takes half of this one.
            ToolStripMenuItem add = new ToolStripMenuItem("Add gauge (shares this space)");
            add.Enabled = this.CanSplit(gauge);
            add.Click += (s, a) => this.SplitGauge(gauge);
            menu.Items.Add(add);

            menu.Items.Add("Delete gauge", null, (s, a) => this.DeleteGauge(gauge));

            menu.Show(this, e.Location);
        }

        /// <summary>
        /// The menu for a click that is not on a gauge: one item, to put a gauge in the gap.
        /// </summary>
        private void ShowEmptySpaceMenu(Point location)
        {
            if (this.layout == null || this.ClientSize.Width <= 0 || this.ClientSize.Height <= 0)
            {
                return;
            }

            double x = (double)location.X / this.ClientSize.Width;
            double y = (double)location.Y / this.ClientSize.Height;

            GaugeLayout? fill = GaugePlacement.FillFreeSpace(this.layout, x, y);

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem item = new ToolStripMenuItem(fill != null ? "Add gauge here" : "No room for a gauge here")
            {
                Enabled = fill != null,
            };

            item.Click += (s, a) =>
            {
                if (fill != null && this.layout != null)
                {
                    this.layout.Gauges.Add(fill);
                    this.Invalidate();
                    this.LayoutEdited?.Invoke(this, EventArgs.Empty);
                }
            };

            menu.Items.Add(item);
            menu.Show(this, location);
        }

        private double Aspect => this.ClientSize.Height > 0 ? (double)this.ClientSize.Width / this.ClientSize.Height : 1.0;

        /// <summary>Whether halving this gauge would leave both halves a usable size.</summary>
        private bool CanSplit(GaugeLayout gauge)
        {
            // Splitting a copy is the way to ask without changing anything.
            GaugeLayout probe = new GaugeLayout { Left = gauge.Left, Top = gauge.Top, Width = gauge.Width, Height = gauge.Height };
            return GaugePlacement.Split(probe, this.Aspect) != null;
        }

        /// <summary>Halve a gauge and put a new, blank one in the freed half.</summary>
        private void SplitGauge(GaugeLayout gauge)
        {
            if (this.layout == null)
            {
                return;
            }

            GaugeLayout? added = GaugePlacement.Split(gauge, this.Aspect);
            if (added == null)
            {
                return;
            }

            // Straight after its neighbour, so the order the dashboard is read in stays natural.
            int index = this.layout.Gauges.IndexOf(gauge);
            this.layout.Gauges.Insert(index + 1, added);

            this.Invalidate();
            this.LayoutEdited?.Invoke(this, EventArgs.Empty);
        }

        private void DeleteGauge(GaugeLayout gauge)
        {
            if (this.layout == null)
            {
                return;
            }

            // A neighbour takes the space if one can, so there is no hole to fill by hand.
            GaugePlacement.Absorb(this.layout, gauge);

            if (!this.layout.Gauges.Remove(gauge))
            {
                return;
            }

            this.Invalidate();
            this.LayoutEdited?.Invoke(this, EventArgs.Empty);
        }

        private GaugeLayout? HitTest(Point point)
        {
            if (this.layout == null)
            {
                return null;
            }

            foreach (GaugeLayout gauge in this.layout.Gauges)
            {
                if (this.BoundsOf(gauge).Contains(point))
                {
                    return gauge;
                }
            }

            return null;
        }

        private Rectangle BoundsOf(GaugeLayout gauge)
        {
            return new Rectangle(
                (int)Math.Round(gauge.Left * this.ClientSize.Width),
                (int)Math.Round(gauge.Top * this.ClientSize.Height),
                Math.Max(1, (int)Math.Round(gauge.Width * this.ClientSize.Width)),
                Math.Max(1, (int)Math.Round(gauge.Height * this.ClientSize.Height)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (this.layout == null || this.layout.Gauges.Count == 0)
            {
                TextRenderer.DrawText(
                    graphics,
                    "No dashboard loaded." + Environment.NewLine + "Use Import ADX to load one.",
                    this.Font,
                    this.ClientRectangle,
                    AppTheme.MutedText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            foreach (GaugeLayout gauge in this.layout.Gauges)
            {
                Rectangle bounds = this.BoundsOf(gauge);
                if (bounds.Width < 4 || bounds.Height < 4)
                {
                    continue;
                }

                bounds.Inflate(-2, -2);
                if (gauge.Kind == GaugeKind.Round)
                {
                    this.DrawRoundGauge(graphics, bounds, gauge);
                }
                else
                {
                    this.DrawTextGauge(graphics, bounds, gauge);
                }
            }
        }

        /// <summary>The current reading, or null when the gauge is unbound or has no data yet.</summary>
        private double? ValueOf(GaugeLayout gauge)
        {
            if (!gauge.IsBound || !this.values.TryGetValue(gauge.PidId!, out double value))
            {
                return null;
            }

            return double.IsNaN(value) ? (double?)null : value;
        }

        /// <summary>
        /// The colour a reading is drawn in: the gauge's own normal and alarm colours, which both the
        /// package and the gauge editor set.
        /// </summary>
        private Color ColorFor(GaugeLayout gauge, double? value)
        {
            if (value == null)
            {
                return AppTheme.MutedText;
            }

            bool alarming = gauge.HasAlarms
                && (value.Value < gauge.AlarmLow || value.Value > gauge.AlarmHigh);

            return FromPacked(alarming ? gauge.AlarmColor : gauge.NormalColor);
        }

        /// <summary>A 0xRRGGBB value as a Color, falling back when a package leaves it black.</summary>
        private static Color FromPacked(int packed)
        {
            Color color = Color.FromArgb((packed >> 16) & 0xFF, (packed >> 8) & 0xFF, packed & 0xFF);

            // Black is what an unset colour looks like, and a black reading on a white face reads as
            // a drawing fault rather than a choice.
            return color.ToArgb() == Color.Black.ToArgb() ? AppTheme.UnsetGauge : color;
        }

        /// <summary>Smallest font this view will shrink to before it gives up and clips.</summary>
        private const float MinimumFontSize = 6f;

        /// <summary>
        /// Flags shared by every measurement and every draw in this view.
        /// </summary>
        /// <remarks>
        /// Measuring and drawing MUST use the same flags or the fit is a fiction. TextRenderer adds
        /// padding by default, so a measurement taken without these reports a width the draw then
        /// exceeds - which is why sizing text to a measured width still produced "0...." in a box
        /// with room to spare. NoPadding makes the two agree; SingleLine keeps a value on one line so
        /// the height measured is the height drawn.
        /// </remarks>
        private const TextFormatFlags FitFlags =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        /// <summary>
        /// The largest font up to <paramref name="startEm"/> that draws <paramref name="text"/> inside
        /// <paramref name="area"/>. The caller owns the returned font.
        /// </summary>
        /// <remarks>
        /// Width has to be measured, not assumed. Sizing on height alone is what made a five-figure
        /// reading render as "22..." in a box with room for it: the font was chosen before anyone knew
        /// how wide the digits were.
        ///
        /// Iterates rather than scaling once. Glyph metrics are only roughly linear in em size -
        /// hinting and rounding at small sizes make a single ratio overshoot - so this closes in,
        /// giving up after a few passes with whatever fits best.
        /// </remarks>
        private static Font FitFont(string text, Rectangle area, FontFamily family, float startEm)
        {
            float em = Math.Max(MinimumFontSize, startEm);
            Font font = new Font(family, em, FontStyle.Regular);

            if (string.IsNullOrEmpty(text) || area.Width <= 0 || area.Height <= 0)
            {
                return font;
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                Size measured = TextRenderer.MeasureText(
                    text, font, new Size(int.MaxValue, int.MaxValue), FitFlags);

                if ((measured.Width <= area.Width && measured.Height <= area.Height)
                    || em <= MinimumFontSize)
                {
                    return font;
                }

                float scale = Math.Min(
                    area.Width / (float)Math.Max(1, measured.Width),
                    area.Height / (float)Math.Max(1, measured.Height));

                // Slightly under the computed ratio, so a pass that lands a hair over does not need
                // another one.
                em = Math.Max(MinimumFontSize, em * scale * 0.96f);

                font.Dispose();
                font = new Font(family, em, FontStyle.Regular);
            }

            return font;
        }

        private void DrawTextGauge(Graphics graphics, Rectangle bounds, GaugeLayout gauge)
        {
            double? value = this.ValueOf(gauge);

            using (Pen border = new Pen(AppTheme.Line))
            {
                graphics.DrawRectangle(border, bounds);
            }

            int titleHeight = Math.Max(12, bounds.Height / 4);
            Rectangle titleArea = new Rectangle(bounds.X, bounds.Y + 1, bounds.Width, titleHeight);

            // A couple of pixels in from the border, so text never touches it.
            Rectangle valueArea = new Rectangle(
                bounds.X + 3, bounds.Y + titleHeight, bounds.Width - 6, bounds.Height - titleHeight - 1);

            using (Font titleFont = FitFont(gauge.Title, titleArea, this.Font.FontFamily, this.Font.Size))
            {
                TextRenderer.DrawText(
                    graphics, gauge.Title, titleFont, titleArea, AppTheme.Text,
                    FitFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }

            string text = value == null ? "--" : value.Value.ToString("F" + Math.Max(0, gauge.Digits));
            using (Font valueFont = FitFont(text, valueArea, this.Font.FontFamily, valueArea.Height * 0.55f))
            {
                TextRenderer.DrawText(
                    graphics, text, valueFont, valueArea, this.ColorFor(gauge, value),
                    FitFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis);
            }
        }

        /// <summary>Smallest dial, in pixels, that gets a scale.</summary>
        private const int MinimumScaleDiameter = 110;

        /// <summary>Aim for about this many labelled divisions when the step is chosen automatically.</summary>
        private const int AutomaticMajorTicks = 6;

        /// <summary>
        /// A 1, 2 or 5 times a power of ten near <paramref name="rough"/>, so tick values read as
        /// 0, 20, 40 rather than 0, 17.3, 34.6.
        /// </summary>
        internal static double NiceStep(double rough)
        {
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double fraction = rough / magnitude;
            double nice = fraction < 1.5 ? 1 : fraction < 3.5 ? 2 : fraction < 7.5 ? 5 : 10;
            return nice * magnitude;
        }

        /// <summary>Tick marks inside the rim of a round gauge, with a number at each major one.</summary>
        private static void DrawScale(
            Graphics graphics, GaugeLayout gauge, PointF centre, float radius, float startAngle, float sweep,
            FontFamily family)
        {
            double span = gauge.RangeHigh - gauge.RangeLow;
            double step;
            double first;
            if (gauge.MajorTicks > 0)
            {
                // The author's choice: an exact number of equal divisions from low to high.
                step = span / gauge.MajorTicks;
                first = gauge.RangeLow;
            }
            else
            {
                step = NiceStep(span / AutomaticMajorTicks);
                first = Math.Ceiling(gauge.RangeLow / step) * step;
            }

            int decimals = step >= 1 ? 0 : Math.Min(4, (int)Math.Ceiling(-Math.Log10(step)));
            string format = "F" + decimals;
            int divisions = Math.Max(0, Math.Min(9, gauge.MinorTicks)) + 1;
            double subStep = step / divisions;

            // Index 0 is the first major tick; negative indexes cover the gap below it.
            int lowest = -(int)Math.Floor(((first - gauge.RangeLow) / subStep) + 1e-6);
            int highest = (int)Math.Floor(((gauge.RangeHigh - first) / subStep) + 1e-6);

            using (Pen major = new Pen(AppTheme.Text, 2f))
            using (Pen minor = new Pen(AppTheme.MutedText, 1f))
            using (Font font = new Font(family, Math.Max(MinimumFontSize, radius / 10f)))
            using (Brush labelBrush = new SolidBrush(AppTheme.MutedText))
            using (StringFormat centred = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            })
            {
                System.Drawing.Text.TextRenderingHint hint = graphics.TextRenderingHint;
                for (int i = lowest; i <= highest; i++)
                {
                    double value = first + (i * subStep);
                    bool isMajor = (((i % divisions) + divisions) % divisions) == 0;
                    double angle = (startAngle + (sweep * ((value - gauge.RangeLow) / span))) * Math.PI / 180.0;
                    float cos = (float)Math.Cos(angle);
                    float sin = (float)Math.Sin(angle);

                    // The arc is stroked 2px wide, so start just inside it.
                    float outer = radius - 3f;
                    float inner = outer - (radius * (isMajor ? 0.10f : 0.055f));
                    graphics.DrawLine(
                        isMajor ? major : minor,
                        centre.X + (cos * inner), centre.Y + (sin * inner),
                        centre.X + (cos * outer), centre.Y + (sin * outer));

                    if (isMajor)
                    {
                        // Greyscale anti-aliasing, not ClearType: at this size the colour fringes of
                        // sub-pixel text read as coloured digits.
                        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        float labelRadius = radius * 0.79f;
                        graphics.DrawString(
                            value.ToString(format),
                            font,
                            labelBrush,
                            centre.X + (cos * labelRadius),
                            centre.Y + (sin * labelRadius),
                            centred);
                    }
                }

                graphics.TextRenderingHint = hint;
            }
        }

        private void DrawRoundGauge(Graphics graphics, Rectangle bounds, GaugeLayout gauge)
        {
            double? value = this.ValueOf(gauge);

            // Keep the dial circular inside whatever rectangle the layout gives it.
            int diameter = Math.Min(bounds.Width, bounds.Height);
            Rectangle dial = new Rectangle(
                bounds.X + ((bounds.Width - diameter) / 2),
                bounds.Y + ((bounds.Height - diameter) / 2),
                diameter,
                diameter);

            // The sweep is centred on straight down, which is where a dial's gap belongs.
            float sweep = Math.Max(30, Math.Min(350, gauge.ArcDegrees));
            float startAngle = 90f + ((360f - sweep) / 2f);

            using (Pen face = new Pen(AppTheme.Line, 2f))
            {
                graphics.DrawArc(face, dial, startAngle, sweep);
            }

            // The alarm band, drawn on the face so an out-of-range reading is obvious at a glance.
            if (gauge.HasAlarms && gauge.RangeHigh > gauge.RangeLow && gauge.AlarmHigh < gauge.RangeHigh)
            {
                float alarmStart = (float)((gauge.AlarmHigh - gauge.RangeLow) / (gauge.RangeHigh - gauge.RangeLow));
                using (Pen red = new Pen(Color.Red, 3f))
                {
                    graphics.DrawArc(red, dial, startAngle + (sweep * alarmStart), sweep * (1f - alarmStart));
                }
            }

            PointF centre = new PointF(dial.X + (dial.Width / 2f), dial.Y + (dial.Height / 2f));
            float radius = dial.Width / 2f;

            // Below this the numbers would be unreadable and the ticks would just be noise.
            bool scale = gauge.ShowScale && dial.Width >= MinimumScaleDiameter && gauge.RangeHigh > gauge.RangeLow;
            if (scale)
            {
                DrawScale(graphics, gauge, centre, radius, startAngle, sweep, this.Font.FontFamily);
            }

            if (value != null && gauge.RangeHigh > gauge.RangeLow)
            {
                double fraction = (value.Value - gauge.RangeLow) / (gauge.RangeHigh - gauge.RangeLow);
                fraction = Math.Max(0, Math.Min(1, fraction));
                double angle = (startAngle + (sweep * fraction)) * Math.PI / 180.0;

                using (Pen needle = new Pen(AppTheme.Highlight, 2f))
                {
                    graphics.DrawLine(
                        needle,
                        centre,
                        new PointF(
                            centre.X + (float)(Math.Cos(angle) * radius * 0.8),
                            centre.Y + (float)(Math.Sin(angle) * radius * 0.8)));
                }
            }

            using (Brush hub = new SolidBrush(AppTheme.Line))
            {
                graphics.FillEllipse(hub, centre.X - 3, centre.Y - 3, 6, 6);
            }

            // Inset from the dial edge: the face is a circle, so text spanning its full width would
            // run outside the arc at top and bottom.
            // Narrower when the scale is drawn, so the title and value stay inside its numbers.
            int textWidth = (int)(dial.Width * (scale ? 0.52f : 0.7f));
            int textLeft = dial.X + ((dial.Width - textWidth) / 2);

            Rectangle titleArea = new Rectangle(textLeft, (int)centre.Y - 24, textWidth, 16);
            using (Font titleFont = FitFont(gauge.Title, titleArea, this.Font.FontFamily, this.Font.Size))
            {
                TextRenderer.DrawText(
                    graphics, gauge.Title, titleFont, titleArea, AppTheme.Text,
                    FitFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }

            string text = value == null ? "--" : value.Value.ToString("F" + Math.Max(0, gauge.Digits));
            Rectangle valueArea = new Rectangle(textLeft, (int)centre.Y + 14, textWidth, 18);
            using (Font valueFont = FitFont(text, valueArea, this.Font.FontFamily, this.Font.Size))
            {
                TextRenderer.DrawText(
                    graphics, text, valueFont, valueArea, this.ColorFor(gauge, value),
                    FitFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }

            Rectangle unitsArea = new Rectangle(textLeft, (int)centre.Y + 30, textWidth, 16);
            using (Font unitsFont = FitFont(gauge.Units, unitsArea, this.Font.FontFamily, this.Font.Size))
            {
                TextRenderer.DrawText(
                    graphics, gauge.Units, unitsFont, unitsArea, AppTheme.MutedText,
                    FitFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
