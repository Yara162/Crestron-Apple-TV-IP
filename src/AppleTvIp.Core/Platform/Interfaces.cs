using System;

namespace AppleTvIp.Core.Platform
{
    public interface ICancelable
    {
        void Cancel();
    }

    /// <summary>
    /// Runs posted actions one at a time, in post order, on one logical thread.
    /// An exception thrown by a posted action is logged and the queue continues.
    /// </summary>
    public interface IScheduler
    {
        void Post(Action action);

        /// <summary>Runs <paramref name="action"/> once on the scheduler thread after the delay.</summary>
        ICancelable After(TimeSpan delay, Action action);

        /// <summary>Runs <paramref name="work"/> off the scheduler thread, then posts done or failed back to it.</summary>
        void RunInBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed);
    }

    /// <summary>Called on the scheduler thread.</summary>
    public interface ITcpHandler
    {
        void OnConnected();
        void OnData(byte[] data);

        /// <summary>Covers refused, timeout, reset and remote close; reason is text for the log.</summary>
        void OnClosed(string reason);
    }

    public interface ITcpConnection
    {
        /// <summary>The local IP of the connected socket, or null before <see cref="ITcpHandler.OnConnected"/>.</summary>
        string LocalAddress { get; }

        void Write(byte[] data);

        /// <summary>After Close no handler call is made.</summary>
        void Close();
    }

    public interface ITcpConnector
    {
        ITcpConnection Connect(string host, int port, ITcpHandler handler);
    }

    public interface IUdpEndpoint
    {
        void Send(string host, int port, byte[] data);
        void Close();
    }

    public interface IUdpFactory
    {
        /// <summary>onReceived(fromIp, data) runs on the scheduler thread.</summary>
        IUdpEndpoint Open(Action<string, byte[]> onReceived);
    }

    public interface IFileStore
    {
        /// <summary>Returns null when the file is missing; failures throw IOException.</summary>
        string Read(string name);
        void Write(string name, string text);
        void Delete(string name);
    }

    public interface ILog
    {
        /// <summary>A diagnostic line (on a processor: the console, while Debug is on).</summary>
        void Debug(string message);

        /// <summary>
        /// An unexpected exception (on a processor: the error log). Never pass credentials. A module
        /// rate-limits these (<see cref="ErrorLimitedLog"/>).
        /// </summary>
        void Error(string message);
    }

    public interface IRandomSource
    {
        byte[] Bytes(int count);
    }
}
