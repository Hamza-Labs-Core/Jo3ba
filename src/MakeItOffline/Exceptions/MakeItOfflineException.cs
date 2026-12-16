using System;

namespace MakeItOffline.Avalonia.Exceptions;

/// <summary>
/// Base exception for all Jo3ba exceptions
/// </summary>
public abstract class MakeItOfflineException : Exception
{
    /// <summary>
    /// User-friendly error message
    /// </summary>
    public string UserMessage { get; set; }

    /// <summary>
    /// Error code for categorization
    /// </summary>
    public string ErrorCode { get; set; }

    /// <summary>
    /// Indicates if the operation can be retried
    /// </summary>
    public bool IsRetryable { get; set; }

    /// <summary>
    /// Additional context data
    /// </summary>
    public object? Context { get; set; }

    protected MakeItOfflineException(
        string message,
        string userMessage,
        string errorCode,
        bool isRetryable = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        UserMessage = userMessage;
        ErrorCode = errorCode;
        IsRetryable = isRetryable;
    }
}
