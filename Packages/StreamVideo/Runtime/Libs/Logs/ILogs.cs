using System;

namespace StreamVideo.Libs.Logs
{
    /// <summary>
    /// Handles logs
    /// </summary>
    internal interface ILogs
    {
        void Info(string message);

        void Warning(string message);

        void Error(string message);

        void Exception(Exception exception);

        string Prefix { get; set; }
    }
}