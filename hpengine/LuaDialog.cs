// NOT ORIGINAL (Lua): windows of the system for what a mod must not be able to change: whether it may use the network. The game waits meanwhile.
using System.Text;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe class LuaDialog
    {
        const int Refuse = 0, AllowButton = 1;

        // True: the player chose Allow. Null: no window could be shown.
        public static bool? Ask(string text)
        {
            // Refuse comes first and is Escape's. Allow is no key's: the player has just pressed Enter, which may still be down.
            int button = Show(text, SDL_MessageBoxFlags.SDL_MESSAGEBOX_WARNING, ("Refuse", Refuse, SDL_MessageBoxButtonFlags.SDL_MESSAGEBOX_BUTTON_ESCAPEKEY_DEFAULT), ("Allow", AllowButton, 0));
            return button == Failed ? null : button == AllowButton;
        }

        public static void Tell(string text)
            => Show(text, SDL_MessageBoxFlags.SDL_MESSAGEBOX_INFORMATION, ("OK", Refuse, SDL_MessageBoxButtonFlags.SDL_MESSAGEBOX_BUTTON_ESCAPEKEY_DEFAULT));

        const int Failed = -2;   // -1: closed without a button

        // On the window's thread; the thread of the game waits for the answer.
        static int Show(string text, SDL_MessageBoxFlags kind, params (string Text, int Id, SDL_MessageBoxButtonFlags Flags)[] buttons) => MainThread.Invoke(() =>
        {
            fixed (byte* title = Encoding.UTF8.GetBytes("HPEngine\0"), message = Encoding.UTF8.GetBytes(text + "\0"), first = Encoding.UTF8.GetBytes(buttons[0].Text + "\0"), last = Encoding.UTF8.GetBytes(buttons[^1].Text + "\0"))
            {
                var list = stackalloc SDL_MessageBoxButtonData[2];
                list[0] = new() { flags = buttons[0].Flags, buttonID = buttons[0].Id, text = first };
                list[1] = new() { flags = buttons[^1].Flags, buttonID = buttons[^1].Id, text = last };
                var data = new SDL_MessageBoxData
                {
                    flags = kind | SDL_MessageBoxFlags.SDL_MESSAGEBOX_BUTTONS_LEFT_TO_RIGHT,
                    window = SDL_GetKeyboardFocus(),
                    title = title,
                    message = message,
                    numbuttons = buttons.Length,
                    buttons = list,
                };
                int pressed = -1;
                if (SDL_ShowMessageBox(&data, &pressed)) return pressed;
                Console.WriteLine("[lua] a window could not be shown: " + SDL_GetError());
                return Failed;
            }
        });
    }
}
