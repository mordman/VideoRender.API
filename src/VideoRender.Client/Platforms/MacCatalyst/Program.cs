using ObjCRuntime;
using UIKit;

namespace VideoRender.Client.Platforms.MacCatalyst;

public class Program
{
    static void Main(string[] args)
    {
        UIApplication.Main(args, null, typeof(AppDelegate));
    }
}
