using PCTune.Core.Models;
using PCTune.Core.Profiles;

namespace PCTune.Core.Peripherals;

/// <summary>Ajustes de periféricos recomendados, con su estado actual (solo lectura).</summary>
public static class PeripheralsPlanner
{
    public static readonly ProfileDefinition Pseudo = new() { Id = "perifericos", Name = "Periféricos" };

    public static List<PlanItem> Build(HardwareReport? hw)
    {
        var items = new List<PlanItem>();

        foreach (var d in Displays.List())
        {
            var t = Tweaks.Create(TweakId.RefreshRate, d.DeviceName);
            var raw = t.ReadRaw();
            items.Add(new PlanItem(TweakId.RefreshRate, $"Frecuencia de {d.Name} ({d.DeviceName.TrimStart('\\', '.')})", TweakScope.User, "max",
                raw, t.Display(raw), t.DisplayTarget("max"), d.CurrentHz >= d.MaxHz, false,
                d.CurrentHz < d.MaxHz ? $"La pantalla admite {d.MaxHz} Hz a esta resolución y funciona a {d.CurrentHz} Hz. Si no aparece más, revisa el cable (DisplayPort o HDMI 2.0+)." : null,
                false, null, d.DeviceName));
        }

        var mouse = Tweaks.Create(TweakId.MouseAcceleration);
        var mouseRaw = mouse.ReadRaw();
        items.Add(new PlanItem(TweakId.MouseAcceleration, mouse.Name, TweakScope.User, "off", mouseRaw, mouse.Display(mouseRaw), mouse.DisplayTarget("off"),
            mouse.Matches(mouseRaw, "off"), false,
            "Sin aceleración, el puntero se mueve siempre lo mismo para el mismo gesto: mejor para juegos y precisión. Puede que tengas que ajustar la sensibilidad (DPI).",
            false, null));

        var usb = Tweaks.Create(TweakId.UsbSelectiveSuspend);
        string? usbRaw = null;
        string? usbError = null;
        try { usbRaw = usb.ReadRaw(); }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException) { usbError = e.Message; }
        var laptop = hw?.Computer?.IsLaptop == true;
        items.Add(new PlanItem(TweakId.UsbSelectiveSuspend, usb.Name, TweakScope.Machine, "off", usbRaw, usb.Display(usbRaw), usb.DisplayTarget("off"),
            usb.Matches(usbRaw, "off"), laptop,
            laptop
                ? "En portátiles ahorra batería: desactívala solo si un periférico USB se desconecta o falla al despertar."
                : "Evita que Windows apague puertos USB inactivos: soluciona desconexiones de ratones, auriculares o DAC.",
            false, usbError));

        return items;
    }

    /// <summary>Elemento para cambiar la salida de audio predeterminada al dispositivo elegido.</summary>
    public static PlanItem AudioItem(AudioOutput target, AudioOutput? current) =>
        new(TweakId.DefaultAudioOutput, "Salida de audio predeterminada", TweakScope.User, target.Id, current?.Id,
            current?.Name ?? "Desconocida", target.Name, current?.Id == target.Id, false, null, false, null);
}
