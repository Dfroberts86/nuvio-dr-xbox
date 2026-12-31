using System.Runtime.InteropServices;

namespace Nuvio.Linux;

public enum GamepadAction
{
    Up, Down, Left, Right, Accept, Back, Menu, LeftShoulder, RightShoulder, Context, Search
}

/// <summary>
/// Optional SDL2 gamepad poller. Maps D-pad/left stick to directional navigation,
/// A = Accept, B = Back, Start = Menu, LB/RB = shoulders. Missing libSDL2 is non-fatal.
/// </summary>
public static class GamepadService
{
    private const string Lib = "libSDL2-2.0.so.0";

    [DllImport(Lib)] private static extern int SDL_Init(uint flags);
    [DllImport(Lib)] private static extern int SDL_NumJoysticks();
    [DllImport(Lib)] private static extern int SDL_IsGameController(int joystickIndex);
    [DllImport(Lib)] private static extern IntPtr SDL_GameControllerOpen(int joystickIndex);
    [DllImport(Lib)] private static extern void SDL_GameControllerClose(IntPtr controller);
    [DllImport(Lib)] private static extern byte SDL_GameControllerGetButton(IntPtr controller, int button);
    [DllImport(Lib)] private static extern short SDL_GameControllerGetAxis(IntPtr controller, int axis);

    public static event Action<GamepadAction> Action;
    private static bool _started;

    public static void Initialize()
    {
        if (_started) return;
        _started = true;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return;
        Task.Run(PollLoop);
    }

    private static void PollLoop()
    {
        try
        {
            const uint SDL_INIT_GAMECONTROLLER = 0x00002000;
            if (SDL_Init(SDL_INIT_GAMECONTROLLER) != 0) return;
        }
        catch
        {
            return;
        }

        IntPtr controller = IntPtr.Zero;
        bool up = false, down = false, left = false, right = false, accept = false, back = false, menu = false, lb = false, rb = false, xbtn = false, ybtn = false;
        while (true)
        {
            try
            {
                if (controller == IntPtr.Zero)
                {
                    int count = SDL_NumJoysticks();
                    for (int i = 0; i < count; i++)
                    {
                        if (SDL_IsGameController(i) != 0)
                        {
                            controller = SDL_GameControllerOpen(i);
                            if (controller != IntPtr.Zero) break;
                        }
                    }
                }

                if (controller != IntPtr.Zero)
                {
                    bool Press(int b) => SDL_GameControllerGetButton(controller, b) != 0;
                    // SDL_GAMECONTROLLER_BUTTON_*: A=0 B=1 X=2 Y=3 Back=4 Guide=5 Start=6 LStick=7 RStick=8 LB=9 RB=10 DPadUp=11 Down=12 Left=13 Right=14
                    short lx = SDL_GameControllerGetAxis(controller, 0);
                    short ly = SDL_GameControllerGetAxis(controller, 1);
                    bool nUp = Press(11) || ly < -16000;
                    bool nDown = Press(12) || ly > 16000;
                    bool nLeft = Press(13) || lx < -16000;
                    bool nRight = Press(14) || lx > 16000;
                    EmitEdge(nUp, ref up, GamepadAction.Up);
                    EmitEdge(nDown, ref down, GamepadAction.Down);
                    EmitEdge(nLeft, ref left, GamepadAction.Left);
                    EmitEdge(nRight, ref right, GamepadAction.Right);
                    EmitEdge(Press(0), ref accept, GamepadAction.Accept);
                    EmitEdge(Press(1), ref back, GamepadAction.Back);
                    EmitEdge(Press(6), ref menu, GamepadAction.Menu);
                    EmitEdge(Press(9), ref lb, GamepadAction.LeftShoulder);
                    EmitEdge(Press(10), ref rb, GamepadAction.RightShoulder);
                    EmitEdge(Press(2), ref xbtn, GamepadAction.Context);
                    EmitEdge(Press(3), ref ybtn, GamepadAction.Search);
                }
            }
            catch
            {
            }
            Thread.Sleep(controller == IntPtr.Zero ? 250 : 40);
        }
    }

    private static void EmitEdge(bool current, ref bool previous, GamepadAction action)
    {
        if (current && !previous)
        {
            try { Action?.Invoke(action); } catch { }
        }
        previous = current;
    }
}
