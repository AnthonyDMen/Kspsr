using System;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Copy the skin so layout changes stay local to Timed Challenges. Fonts,
    // textures and control states come from the player's running KSP instance.
    internal sealed class ChallengeSkin : IDisposable
    {
        internal readonly GUISkin Skin;
        internal readonly GUIStyle Title, Heading, Pilot, Status, Tab, Choice, Primary, Frame, Sidebar;

        internal ChallengeSkin(GUISkin stock)
        {
            Skin = UnityEngine.Object.Instantiate(stock);
            Frame = new GUIStyle(stock.window) { padding = new RectOffset(22, 22, 16, 20) };
            Sidebar = new GUIStyle(stock.box) { padding = new RectOffset(12, 12, 12, 12) };
            Skin.scrollView.padding = new RectOffset(16, 16, 14, 14);
            Skin.box.padding = new RectOffset(10, 10, 10, 10);
            Skin.label.richText = false;
            Skin.label.wordWrap = true;
            Skin.label.stretchWidth = true;
            Skin.label.fontSize = 16;
            Skin.label.padding = new RectOffset(0, 0, 2, 2);
            Skin.label.margin = new RectOffset(3, 3, 4, 6);
            Title = Label(28, TextAnchor.MiddleLeft);
            Heading = Label(21, TextAnchor.MiddleLeft);
            Pilot = Label(17, TextAnchor.MiddleRight);
            Status = Label(14, TextAnchor.MiddleRight);

            Skin.textField.richText = false;
            Skin.button.richText = false;
            Skin.button.wordWrap = true;
            Skin.button.fontSize = 16;
            Skin.button.padding = new RectOffset(10, 10, 8, 8);
            Skin.textField.fontSize = 16;
            Skin.textField.padding = new RectOffset(9, 6, 8, 8);
            Skin.button.margin = new RectOffset(3, 3, 4, 4);
            Skin.button.onNormal.textColor = stock.label.normal.textColor;
            Skin.button.onHover.textColor = stock.label.normal.textColor;
            Tab = new GUIStyle(Skin.button) { fixedHeight = 40 };
            Choice = new GUIStyle(Skin.button) { alignment = TextAnchor.MiddleLeft };
            Choice.padding.left = 14;
            Primary = new GUIStyle(Skin.button) { fontSize = 17 };
            Primary.normal.textColor = stock.label.normal.textColor;
        }

        private GUIStyle Label(int size, TextAnchor alignment)
        {
            return new GUIStyle(Skin.label) {
                fontSize = size, stretchWidth = true, fontStyle = FontStyle.Bold, alignment = alignment,
                wordWrap = false, clipping = TextClipping.Clip, margin = new RectOffset(3, 3, 0, 0)
            };
        }

        public void Dispose() => UnityEngine.Object.Destroy(Skin);
    }
}
