using System.Collections.Concurrent;
using Soundbar.Shell;

namespace Soundbar.Audio;

/// <summary>
/// The one thread that touches Core Audio objects. They are not marshalable between the UI's
/// single-threaded apartment and the multithreaded one, and session notifications are only
/// delivered to clients registered from the MTA, so every COM call is queued here in order.
/// </summary>
internal static class AudioThread
{
    private static readonly BlockingCollection<Action> Queue = new();

    static AudioThread()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Soundbar audio" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public static void Post(Action action) => Queue.Add(action);

    private static void Run()
    {
        foreach (Action action in Queue.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception e) { Log.Error("Audio thread", e); }
        }
    }
}
