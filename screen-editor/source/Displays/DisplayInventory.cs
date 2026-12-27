using System.ComponentModel;

namespace JungleScreen;

internal sealed record DisplayInventory(List<JungleEndpoint> Panels, DisplayMonitor[] Monitors,
    bool HostActive, List<string> Notes)
{
    internal static DisplayInventory Read()
    {
        List<JungleEndpoint> panels = [];
        List<string> notes = [];
        DisplayMonitor[] monitors = [];
        foreach (var bus in new[] { WindowsDeviceInterfaces.ComPort, WindowsDeviceInterfaces.Hid })
        {
            try
            {
                foreach (var (kind, path) in PanelAccess.Present(bus, notes))
                {
                    if (kind == PanelKind.Numeric)
                        notes.Add("0416:8001 · возможный MC-3. Числовой индикатор без вывода сцены.");
                    else
                        panels.Add(new(kind, path));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
            {
                notes.Add(bus == WindowsDeviceInterfaces.Hid ? "Поиск HID недоступен." : "Поиск COM недоступен.");
            }
        }
        try { monitors = MonitorCatalog.Discover(); }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            notes.Add("Не удалось проверить маршруты Windows. Доступны только USB-дисплеи.");
        }
        bool cougarBusy = panels.Any(x => x.Kind == PanelKind.Cougar) && PanelAccess.CougarHostActive();
        bool corsairBusy = panels.Any(x => x.Kind == PanelKind.Corsair) && PanelAccess.CorsairHostActive();
        bool blocked = panels.Count > 0 && PanelAccess.HostActive();
        return Build(panels, monitors, blocked, cougarBusy, notes, corsairBusy);
    }

    internal static DisplayInventory Build(List<JungleEndpoint> panels, DisplayMonitor[] monitors,
        bool blocked, bool cougarBusy, List<string> notes, bool corsairBusy = false)
    {
        if (cougarBusy && panels.RemoveAll(x => x.Kind == PanelKind.Cougar) != 0)
            notes.Add("COUGAR занят другой программой.");
        if (corsairBusy && panels.RemoveAll(x => x.Kind == PanelKind.Corsair) != 0)
            notes.Add("Corsair ELITE LCD занят. Проверьте iCUE и Corsair.Service.");
        if (panels.GroupBy(x => x.Key).Any(g => g.Count() > 1))
        {
            notes.Add("Неоднозначные интерфейсы USB исключены.");
            panels = panels.GroupBy(x => x.Key).Where(g => g.Count() == 1).Select(g => g.First()).ToList();
        }
        return new(panels, monitors, blocked, notes.Distinct().ToList());
    }
}
