using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using DXVision;
using ZX;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// One setting as a drop-down (user, 2026-12-02: drop-downs instead of "click to switch" buttons): a label, the game's
    /// own combo box and, optionally, a line under it that says what the current choice means. Setting the items or the
    /// choice from code does not count as a pick. Players who may not change it see the same box, but it does not open.
    /// </summary>
    internal sealed class OptionBox
    {
        public readonly DXTextObject Label;
        public readonly ZXComboBox Box;
        public readonly DXTextObject Description;
        private readonly Action<int> _pick;
        private bool _setting;
        private bool _centred;

        public OptionBox(DXObject parent, float x, float y, float width, float labelWidth, float height, string label, Action<int> pick, float descriptionHeight = 0, bool smallLabel = false)
        {
            _pick = pick;
            Label = new DXTextObject
            {
                TextRenderer = (smallLabel ? TextTemplates.Interface.get_Normal() : TextTemplates.Interface.get_NormalBig()).GetNewStyle(null, ContentAlignment.MiddleLeft),
                Text = label,
                Clip = true,
                MouseClickInteractionEnabled = false,
            };
            Label.Size = new SizeF(labelWidth, height);
            Label.Location = new PointF(x, y);
            parent.AddObject(Label);

            Box = new ZXComboBox { TextWhenNoItemSelected = " " };
            Box.Size = new SizeF(width - labelWidth, height);
            Box.Location = new PointF(x + labelWidth, y);
            Box.SelectedIndexChanged += _ =>
            {
                if (_setting || Box.SelectedIndex < 0) return;
                try { _pick(Box.SelectedIndex); }
                catch (Exception ex) { Log.Error("UI: option '" + label + "' failed", ex); }
            };
            parent.AddObject(Box);

            if (descriptionHeight <= 0) return;
            Description = new DXTextObject
            {
                TextRenderer = TextTemplates.Interface.get_Normal().GetNewStyle(null, ContentAlignment.TopLeft),
                Text = " ",
                Clip = true,
                MouseClickInteractionEnabled = false,
                ColorHue = Color.FromArgb(255, 200, 200, 180),
            };
            Description.Size = new SizeF(width, descriptionHeight);
            Description.Location = new PointF(x, y + height + DXScene.ScreenVirtualUnit * 2f);
            parent.AddObject(Description);
        }

        /// <summary>Items, the current choice, whether this player may change it, whether it shows, and its description.</summary>
        public void Set(IList<string> items, int index, bool enabled, bool visible, string description = null)
        {
            _setting = true;
            try
            {
                if (!Box.Items.SequenceEqual(items)) Box.Items = items.ToList();
                // The list's rows normally appear in the next frame; the choice needs them now.
                var rows = Box.ListView.Rows;
                while (rows.Count > Box.Items.Count) Box.ListView.DeleteRow(rows[rows.Count - 1]);
                while (rows.Count < Box.Items.Count)
                    Box.ListView.AddRow(new DXTextObject { TextRenderer = TextTemplates.Interface.get_NormalBig() });
                for (int i = 0; i < Box.Items.Count; i++)
                    if (rows[i].Cells[0].Object is DXTextObject t && t.Text != Box.Items[i]) t.Text = Box.Items[i];
                if (Box.SelectedIndex != index) Box.SelectedIndex = index;
            }
            finally { _setting = false; }
            // The game's combo box draws its text at the top; centred looks like the other controls (after it joined the scene).
            if (!_centred && Box.ButtonTextRenderer != null && Box.Scene != null)
            {
                Box.ButtonTextRenderer = TextTemplates.Interface.get_NormalBig().GetNewStyle(null, ContentAlignment.MiddleLeft);
                _centred = true;
            }
            Box.MouseClickInteractionEnabled = enabled;
            Box.Visible = visible;
            Label.Visible = visible;
            if (Description == null) return;
            Description.Visible = visible;
            string text = string.IsNullOrEmpty(description) ? " " : description;
            if (Description.Text != text) Description.Text = text;
        }
    }
}
