using HidSharp;
using LinkControl.Core.Hid;

namespace LinkControl.Core.Devices.Controllers;

public static class ControllerFactory
{
    /// <param name="ledCount">ARGB LED count per channel id from settings; null = driver default.</param>
    public static ICoolingController Create(HidDevice device, ControllerModel model, string serial, Func<string, int?>? ledCount = null)
    {
        var io = HidSharpTransport.Open(device);
        return model.Family switch
        {
            ControllerFamily.CommanderPro => new CommanderPro(io, model, serial, ledCount),
            ControllerFamily.CommanderCore => new CommanderCore(io, model, serial),
            _ => throw new NotSupportedException(model.Name),
        };
    }
}
