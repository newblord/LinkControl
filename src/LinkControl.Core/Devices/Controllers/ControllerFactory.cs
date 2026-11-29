using HidSharp;
using LinkControl.Core.Hid;

namespace LinkControl.Core.Devices.Controllers;

public static class ControllerFactory
{
    /// <param name="ledCount">ARGB LED count per channel id from settings; null = driver default.</param>
    /// <param name="coreLighting">Let LinkControl drive Commander CORE / CORE XT / ST lighting (keeps the device in software mode).</param>
    public static ICoolingController Create(HidDevice device, ControllerModel model, string serial,
        Func<string, int?>? ledCount = null, bool coreLighting = false)
    {
        var io = HidSharpTransport.Open(device);
        return model.Family switch
        {
            ControllerFamily.CommanderPro => new CommanderPro(io, model, serial, ledCount),
            ControllerFamily.CommanderCore => new CommanderCore(io, model, serial, coreLighting),
            ControllerFamily.CommanderDuo => new CommanderDuo(io, model, serial),
            ControllerFamily.HydroPlatinum => new HydroPlatinum(io, model, serial),
            _ => throw new NotSupportedException(model.Name),
        };
    }
}
