using System;
using System.Collections.Generic;
using System.Threading;
using StremioXbox.Core;
using Windows.Gaming.Input;
using Windows.UI.Xaml;

// Controlled readings and timer ticks exercise the real polling loop without Xbox hardware.
namespace Windows.Gaming.Input
{
    [Flags]
    public enum GamepadButtons
    {
        DPadUp = 1, DPadDown = 2, DPadLeft = 4, DPadRight = 8,
        A = 16, X = 32, Y = 64, View = 128, Menu = 256,
        LeftShoulder = 512, RightShoulder = 1024, LeftThumbstick = 2048
    }

    public struct GamepadReading
    {
        public GamepadButtons Buttons;
        public double LeftThumbstickX, LeftThumbstickY, RightThumbstickY, LeftTrigger, RightTrigger;
    }

    public class Gamepad
    {
        public static List<Gamepad> Gamepads { get; } = new List<Gamepad>();
        public GamepadReading Reading;
        public GamepadReading GetCurrentReading() => Reading;
    }
}

namespace Windows.UI.Xaml
{
    public class DispatcherTimer
    {
        private bool _running;
        public static DispatcherTimer Current { get; private set; }
        public DispatcherTimer() => Current = this;
        public TimeSpan Interval { get; set; }
        public event EventHandler Tick;
        public void Start() => _running = true;
        public void Stop() => _running = false;
        public void Fire()
        {
            if (_running)
            {
                Tick(this, EventArgs.Empty);
            }
        }
    }
}

internal static class Program
{
    private static void Main()
    {
        if (InputTiming.Elapsed(int.MinValue, int.MaxValue - 33) != 34 ||
            InputTiming.Elapsed(5, -10) != 15 || InputTiming.Elapsed(int.MinValue, 0) < 10000)
            throw new Exception("Tick rollover");
        Console.WriteLine("PASS Signed boundary, rollover and long uptime");

        foreach (var hz in new[] { 30, 60, 120 })
        {
            double distance = 0;
            for (var frame = 1; frame <= hz; frame++)
            {
                var seconds = InputTiming.FrameSeconds(frame * 1000 / hz, (frame - 1) * 1000 / hz);
                distance += InputTiming.CursorDistance(1, seconds);
            }

            if (Math.Abs(distance - 1500) > 0.001) throw new Exception("Cursor speed " + distance);
            Console.WriteLine("PASS " + hz + " Hz cursor " + distance);
        }

        if (InputTiming.CursorDistance(Math.Sqrt(2), InputTiming.FrameSeconds(2000, 0)) != 75 ||
            InputTiming.CursorDistance(0.15, 1) != 0 || InputTiming.CursorDistance(1, InputTiming.FrameSeconds(0, null)) != 25)
            throw new Exception("Pointer bounds");
        Console.WriteLine("PASS Diagonal, dead zone and pause bounds");

        var first = new Gamepad();
        var second = new Gamepad();
        var input = new GamepadInput();
        var events = new List<PadButton>();
        var cursor = default(GamepadReading);
        var polls = 0;
        input.Pressed += events.Add;
        input.Polled += sample =>
        {
            cursor = sample;
            polls++;
        };

        void Check(string name, string expected = "", int count = 1)
        {
            DispatcherTimer.Current.Fire();
            var actual = string.Join(",", events);
            if (actual != expected || polls != count)
            {
                throw new Exception($"{name}: got '{actual}' and {polls} polls, expected '{expected}' and {count}");
            }

            Console.WriteLine("PASS " + name);
            events.Clear();
            polls = 0;
        }

        input.Start();
        Check("No controllers", count: 0);
        Gamepad.Gamepads.Add(first);
        Gamepad.Gamepads.Add(second);
        second.Reading.Buttons = GamepadButtons.A;
        Check("Second controller activates", "A");
        first.Reading.Buttons = GamepadButtons.A;
        Check("Independent button edges", "A");
        Gamepad.Gamepads.Reverse();
        Check("Reordering devices does not re-press");
        second.Reading.Buttons = first.Reading.Buttons = GamepadButtons.Menu;
        Check("Simultaneous presses toggle once", "Menu");
        second.Reading.Buttons = GamepadButtons.DPadDown;
        Check("Second controller takes over", "Down");
        first.Reading.Buttons = GamepadButtons.X;
        Check("First controller takes over", "X");
        Thread.Sleep(430);
        Check("Old device cannot keep repeating");
        Gamepad.Gamepads.Remove(first);
        Check("Disconnect does not replay held direction");
        second.Reading.Buttons = 0;
        second.Reading.LeftThumbstickX = 0.85;
        second.Reading.LeftThumbstickY = 0.8;
        Check("Diagonal has one dominant direction", "Right");
        second.Reading.LeftThumbstickY = 0.9;
        Check("Small drift keeps the same axis");
        second.Reading.Buttons = GamepadButtons.DPadUp;
        Check("D-pad overrides stick", "Up");
        Thread.Sleep(430);
        Check("Active direction repeats", "Up");
        input.Stop();
        Check("Background does not poll", count: 0);
        Gamepad.Gamepads.Add(first);
        input.Start();
        Check("Resume suppresses both held buttons");
        first.Reading.Buttons |= GamepadButtons.A;
        Check("Fresh input after resume", "A");
        first.Reading = second.Reading = default;
        Check("Neutral readings");
        input.StickIsCursor = true;
        second.Reading.RightThumbstickY = 0.75;
        Check("Cursor movement on second pad");
        if (cursor.RightThumbstickY != 0.75)
        {
            throw new Exception("Lost second controller scroll");
        }

        second.Reading = default;
        first.Reading.LeftThumbstickX = 0.9;
        Check("Cursor returns to first pad without D-pad events");
        if (cursor.LeftThumbstickX != 0.9)
        {
            throw new Exception("Lost first controller cursor movement");
        }
    }
}
