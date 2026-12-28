using System;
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
    /// Polls the first connected controller (independent of which XAML element has focus)
    /// and raises <see cref="Pressed"/> on button-down, with auto-repeat for held directions.
    /// </summary>
    public sealed class GamepadInput
    {
        private const double StickThreshold = 0.6;
        private const double TriggerThreshold = 0.5;
        private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);
        private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(110);

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        private uint _previous;
        private PadButton? _held;
        private static readonly PadButton[] Buttons = (PadButton[])Enum.GetValues(typeof(PadButton));
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private TimeSpan _nextRepeat;
        private bool _resuming;
        private uint _suppressed;
        private bool _horizontal;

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
            _previous = 0;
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
            if (pads.Count == 0)
            {
                _previous = 0;
                _held = null;
                _suppressed = 0;
                _resuming = false;
                return;
            }

            var reading = pads[0].GetCurrentReading();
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
            if (!_held.HasValue || Math.Abs(difference) > 0.15)
            {
                _horizontal = difference > 0;
            }

            if (_horizontal)
            {
                stickY = 0;
            }
            else
            {
                stickX = 0;
            }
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

            // Ignore only the buttons carried over from the system UI. A held
            // trigger must not lock out every other button after resuming.
            if (_resuming)
            {
                _suppressed = state;
                _resuming = false;
            }

            _suppressed &= state;
            state &= ~_suppressed;
            var now = _clock.Elapsed;
            var newlyPressed = state & ~_previous;
            _previous = state;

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

            Polled?.Invoke(reading);
        }
    }
}
