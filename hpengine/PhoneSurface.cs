using HP1.UEScript;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    // A phone takes the window's surface away while the app is in the background (Android: surfaceDestroyed; SDL reports
    // the window minimised from its pause until its resume). Asking SDL GPU's Vulkan backend for a swapchain texture then
    // is fatal one step later (seen with SDL 3.5.0-b733aef in the Android emulator: the acquire destroys the lost surface,
    // cannot make a new one without a native window and returns "Failed to recreate Vulkan surface!" with the destroyed
    // handle kept; the first acquire after the resume destroys it again and the process dies in
    // VULKAN_INTERNAL_AcquireSwapchainTexture). So a frame is not presented while the surface is gone; the first acquire
    // after the resume makes the new surface and swapchain. A desktop's minimised window is not this: SDL gives no texture
    // there and the frame is counted as not shown, as before.
    // SDL's minimised flag alone can be late on Android: it is set when this thread takes SDL's pause from the event queue,
    // and the surface goes without waiting for that for long (in the emulator HP2, sent to the background while a level
    // loaded, never saw the flag at all; and twice in four runs of the check HP2 died in the acquire as above, once before
    // the flag was seen). The activity's own onPause comes first (about 370 ms before surfaceDestroyed in the emulator)
    // and sets Paused on the system's thread. Not proven to be the whole cause: the death was not reproduced on demand.
    static unsafe class PhoneSurface
    {
        public static volatile bool Paused;   // between the activity's onPause and onResume (Android)

        public static bool Gone(SDL_Window* window) =>
            UEHandheld.Device && (Paused || (SDL_GetWindowFlags(window) & SDL_WindowFlags.SDL_WINDOW_MINIMIZED) != 0);
    }
}
