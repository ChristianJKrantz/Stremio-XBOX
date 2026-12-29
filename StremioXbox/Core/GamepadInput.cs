using System;
using System.Collections.Generic;
using System.Diagnostics;
using Windows.Gaming.Input;
using Windows.UI.Xaml;

namespace StremioXbox.Core
{
    /// <summary>Controller buttons the app reacts to. B is left to the system back event.</summary>
    public enum PadButton
    {
        Up,
        Down,
        Left,
        Right,
        A,
        X,
        Y,
        View,
        Menu,
        LeftShoulder,
        RightShoulder,
        LeftStick, // Stick click: toggles the app's cursor.
        LeftTrigger, // Triggers count as pressed past half way and repeat while held.
        RightTrigger,
    }

    /// <summary>
    /// Polls all connected controllers (independent of which XAML element has focus)
    /// and raises <see cref="Pressed"/> on button-down, with auto-repeat for held directions.
    /// </summary>
    public sealed class GamepadInput
    {
        private const double StickThreshold = 0.6;
        private const double TriggerThreshold = 0.5;
        private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);
        private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(110);

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        private struct PadState
        {
            public uint Buttons;
            public uint Suppressed;
            public bool Horizontal;
            public bool StickActive;
        }

        // Swap the snapshots every poll so disconnected pads disappear without allocating per frame.
        private Dictionary<Gamepad, PadState> _previous = new Dictionary<Gamepad, PadState>();
        private Dictionary<Gamepad, PadState> _current = new Dictionary<Gamepad, PadState>();
        private Gamepad _active;
        private PadButton? _held;
        private static readonly PadButton[] Buttons = (PadButton[])Enum.GetValues(typeof(PadButton));
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private TimeSpan _nextRepeat;
        private bool _resuming;

        public GamepadInput()
        {
            _timer.Tick += (sender, e) => Poll();
        }

        /// <summary>Raised on the UI thread when a button is pressed (or a held direction repeats).</summary>
        public event Action<PadButton> Pressed;

        /// <summary>Raised on every poll (~60 Hz) with the raw reading, for the app's cursor.</summary>
        public event Action<GamepadReading> Polled;

        /// <summary>When true the left stick no longer acts as a D-pad (it moves the cursor instead).</summary>
        public bool StickIsCursor { get; set; }

        public void Start()
        {
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _held = null;
            _previous.Clear();
            _current.Clear();
            _active = null;
            _resuming = true;
        }

        // Buttons that repeat while held: the directions and the triggers (rewind / fast-forward).
        private static bool Repeats(PadButton button)
        {
            return button <= PadButton.Right || button == PadButton.LeftTrigger || button == PadButton.RightTrigger;
        }

        private void Poll()
        {
            var pads = Gamepad.Gamepads;
            Gamepad selected = null;
            var reading = default(GamepadReading);
            uint newlyPressed = 0;
            var bestPriority = -1;
            for (var i = 0; i < pads.Count; i++)
            {
                var pad = pads[i];
                var sample = pad.GetCurrentReading();
                _previous.TryGetValue(pad, out var state);
                var buttons = ReadButtons(sample, ref state);
                // Suppress only buttons carried over from the system UI on this pad.
                state.Suppressed = _resuming ? buttons : state.Suppressed & buttons;
                buttons &= ~state.Suppressed;
                var pressed = buttons & ~state.Buttons;
                state.Buttons = buttons;
                _current[pad] = state;

                // One action source per tick prevents two simultaneous A presses from
                // activating a title and then immediately choosing its first option.
                var cursorMoving = StickIsCursor && MovingCursor(sample);
                var priority = pressed != 0 ? 2 : cursorMoving ? 1 : 0;
                if (priority > bestPriority || (priority == bestPriority && pad == _active))
                {
                    selected = pad;
                    reading = sample;
                    newlyPressed = pressed;
                    bestPriority = priority;
                }
            }

            _resuming = false;
            _previous.Clear();
            var spare = _previous;
            _previous = _current;
            _current = spare;

            if (_active != selected)
            {
                _active = selected;
                _held = null;
            }

            if (selected != null)
            {
                Dispatch(_previous[selected].Buttons, newlyPressed);
                Polled?.Invoke(reading);
            }
        }

        private static bool MovingCursor(GamepadReading reading)
        {
            var x = reading.LeftThumbstickX;
            var y = reading.LeftThumbstickY;
            return x * x + y * y > 0.15 * 0.15 || Math.Abs(reading.RightThumbstickY) > 0.2;
        }

        private uint ReadButtons(GamepadReading reading, ref PadState pad)
        {
            var buttons = reading.Buttons;
            var stickX = StickIsCursor ? 0 : reading.LeftThumbstickX;
            var stickY = StickIsCursor ? 0 : reading.LeftThumbstickY;
            const GamepadButtons dpad = GamepadButtons.DPadUp | GamepadButtons.DPadDown |
                GamepadButtons.DPadLeft | GamepadButtons.DPadRight;
            if ((buttons & dpad) != 0)
            {
                stickX = stickY = 0;
            }

            // Keep a diagonal tilt on one axis until the other clearly dominates.
            var difference = Math.Abs(stickX) - Math.Abs(stickY);
            if (!pad.StickActive || Math.Abs(difference) > 0.15)
            {
                pad.Horizontal = difference > 0;
            }

            if (pad.Horizontal)
            {
                stickY = 0;
            }
            else
            {
                stickX = 0;
            }
            pad.StickActive = Math.Abs(stickX) > StickThreshold || Math.Abs(stickY) > StickThreshold;
            uint state = 0;

            void Set(PadButton button, bool on)
            {
                if (on)
                {
                    state |= 1u << (int)button;
                }
            }

            Set(PadButton.Up, (buttons & GamepadButtons.DPadUp) != 0 || stickY > StickThreshold);
            Set(PadButton.Down, (buttons & GamepadButtons.DPadDown) != 0 || stickY < -StickThreshold);
            Set(PadButton.Left, (buttons & GamepadButtons.DPadLeft) != 0 || stickX < -StickThreshold);
            Set(PadButton.Right, (buttons & GamepadButtons.DPadRight) != 0 || stickX > StickThreshold);
            Set(PadButton.A, (buttons & GamepadButtons.A) != 0);
            Set(PadButton.X, (buttons & GamepadButtons.X) != 0);
            Set(PadButton.Y, (buttons & GamepadButtons.Y) != 0);
            Set(PadButton.View, (buttons & GamepadButtons.View) != 0);
            Set(PadButton.Menu, (buttons & GamepadButtons.Menu) != 0);
            Set(PadButton.LeftShoulder, (buttons & GamepadButtons.LeftShoulder) != 0);
            Set(PadButton.RightShoulder, (buttons & GamepadButtons.RightShoulder) != 0);
            Set(PadButton.LeftStick, (buttons & GamepadButtons.LeftThumbstick) != 0);
            Set(PadButton.LeftTrigger, reading.LeftTrigger > TriggerThreshold);
            Set(PadButton.RightTrigger, reading.RightTrigger > TriggerThreshold);

            return state;
        }

        private void Dispatch(uint state, uint newlyPressed)
        {
            var now = _clock.Elapsed;

            foreach (var button in Buttons)
            {
                if ((newlyPressed & (1u << (int)button)) == 0)
                {
                    continue;
                }

                if (Repeats(button))
                {
                    _held = button;
                    _nextRepeat = now + RepeatDelay;
                }

                Pressed?.Invoke(button);
            }

            if (_held.HasValue)
            {
                if ((state & (1u << (int)_held.Value)) == 0)
                {
                    _held = null;
                }
                else if (now >= _nextRepeat)
                {
                    _nextRepeat = now + RepeatInterval;
                    Pressed?.Invoke(_held.Value);
                }
            }
        }
    }
}
