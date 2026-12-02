namespace Cockpit.Core.Rendering;

// The render backend the operator picks for the app to draw with (AC-67). On macOS it maps to Avalonia's native
// rendering mode; on Windows (AC-2460) Angle/Wgl/Software map to Win32 rendering modes; elsewhere it is inert. `Auto` leaves Avalonia's
// own `UsePlatformDetect()` selection alone (Metal on macOS), and is the default.
public enum RenderBackendChoice
{
    Auto,
    Metal,
    OpenGl,
    Software,
    Angle,
    Wgl,
}
