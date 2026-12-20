    namespace Vyaya.Models;

    public enum LocalWebServerState
    {
        Stopped,
        Starting,
        Running,
        Error
    }

    public class LocalWebServerStatus
    {
        public LocalWebServerState State { get; set; } = LocalWebServerState.Stopped;
        public string? IpAddress { get; set; }
        public int Port { get; set; }
        public string? Url { get; set; }
        public string? PinCode { get; set; }
        public string Message { get; set; } = "Web server is stopped.";

        public bool IsRunning => State == LocalWebServerState.Running;
    }