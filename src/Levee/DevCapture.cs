namespace Levee;

// STUB of levee-016/dev-trace's per-call capture, with the members dev-inbox reads: that branch's DevCapture.cs replaces
// this file whole at integration (it makes one per observed call and enters it as Current).

internal sealed class DevCapture
{
    private static readonly AsyncLocal<DevCapture?> Ambient = new();

    public static volatile bool On;

    public static DevCapture? Current => On ? Ambient.Value : null;

    private readonly List<(long Since, DevProviderCall Call)> _providers = [];

    public string CallId { get; } = DevShapes.NewId();

    public void Provider(long since, DevProviderCall call)
    {
        lock (_providers)
        {
            _providers.Add((since, call));
        }
    }
}
