using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SlopMod
{
    /// <summary>
    /// On-screen readout of what is being held, for recordings: keyboard keys, mouse buttons, and for
    /// each controller its buttons and both sticks. Drawn in the bottom-right corner.
    /// </summary>
    internal sealed class InputDisplay : MonoBehaviour
    {
        private const float Width = 300f;
        private const float PadHeight = 96f;
        private const float StickSize = 48f;

        private static InputDisplay _instance;
        private static bool _enabled;

        private readonly StringBuilder _text = new StringBuilder();
        private GUIStyle _style;

        internal static bool Enabled { get { return _enabled; } }

        internal static void Toggle()
        {
            if (_instance == null)
            {
                GameObject go = new GameObject("SlopMod_InputDisplay");
                Object.DontDestroyOnLoad(go);
                _instance = go.AddComponent<InputDisplay>();
            }
            _enabled = !_enabled;
        }

        private void OnGUI()
        {
            if (!_enabled || Event.current.type != EventType.Repaint) return;

            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label);
                _style.fontSize = 14;
                _style.wordWrap = true;
                _style.normal.textColor = Color.white;
            }

            float x = Screen.width - Width - 12f;
            float y = Screen.height - 12f;

            var pads = Gamepad.all;
            for (int i = pads.Count - 1; i >= 0; i--)
            {
                y -= PadHeight + 4f;
                DrawPad(pads[i], i + 1, new Rect(x, y, Width, PadHeight));
            }

            y -= 52f;
            Backdrop(new Rect(x, y, Width, 48f));
            GUI.Label(new Rect(x + 8f, y + 4f, Width - 16f, 42f), "Keys: " + HeldKeys(), _style);
        }

        private string HeldKeys()
        {
            _text.Length = 0;

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                var keys = keyboard.allKeys;
                for (int i = 0; i < keys.Count; i++)
                {
                    if (keys[i] != null && keys[i].isPressed) Append(keys[i].displayName);
                }
            }

            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.isPressed) Append("LMB");
                if (mouse.rightButton.isPressed) Append("RMB");
                if (mouse.middleButton.isPressed) Append("MMB");
            }

            return _text.ToString();
        }

        private void DrawPad(Gamepad pad, int number, Rect area)
        {
            Backdrop(area);

            _text.Length = 0;
            // The face buttons are printed differently on each controller, so use its own names for them
            // (A/B/X/Y on Xbox).
            if (pad.buttonSouth.isPressed) Append(pad.buttonSouth.displayName);
            if (pad.buttonEast.isPressed) Append(pad.buttonEast.displayName);
            if (pad.buttonWest.isPressed) Append(pad.buttonWest.displayName);
            if (pad.buttonNorth.isPressed) Append(pad.buttonNorth.displayName);
            if (pad.leftShoulder.isPressed) Append("LB");
            if (pad.rightShoulder.isPressed) Append("RB");
            if (pad.leftTrigger.isPressed) Append("LT");
            if (pad.rightTrigger.isPressed) Append("RT");
            if (pad.startButton.isPressed) Append("Start");
            if (pad.selectButton.isPressed) Append("Select");
            if (pad.leftStickButton.isPressed) Append("L3");
            if (pad.rightStickButton.isPressed) Append("R3");
            if (pad.dpad.up.isPressed) Append("Up");
            if (pad.dpad.down.isPressed) Append("Down");
            if (pad.dpad.left.isPressed) Append("Left");
            if (pad.dpad.right.isPressed) Append("Right");

            float stickY = area.y + 40f;
            DrawStick(new Rect(area.x + 8f, stickY, StickSize, StickSize), pad.leftStick.ReadValue());
            DrawStick(new Rect(area.x + 64f, stickY, StickSize, StickSize), pad.rightStick.ReadValue());

            GUI.Label(new Rect(area.x + 8f, area.y + 4f, area.width - 16f, 36f), "Pad " + number + ": " + _text, _style);
        }

        private static void DrawStick(Rect box, Vector2 value)
        {
            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.15f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);

            float reach = (box.width - 8f) * 0.5f;
            GUI.color = Color.green;
            GUI.DrawTexture(new Rect(box.center.x + value.x * reach - 4f, box.center.y - value.y * reach - 4f, 8f, 8f),
                            Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static void Backdrop(Rect rect)
        {
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private void Append(string word)
        {
            if (_text.Length > 0) _text.Append("  ");
            _text.Append(word);
        }
    }
}
