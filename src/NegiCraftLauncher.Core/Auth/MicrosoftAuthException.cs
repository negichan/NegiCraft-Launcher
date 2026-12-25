using System;

namespace NegiCraftLauncher.Core.Auth;

public enum MicrosoftAuthErrorKind
{
    MissingClientId,
    InvalidClientId,
    Cancelled,
    AccessDenied,
    ExpiredToken,
    NoXboxAccount,
    XboxUnavailableInRegion,
    AdultVerificationRequired,
    ChildAccount,
    NoMinecraftLicense,
    InvalidResponse,
    NetworkError,
    ServiceError,
}

public sealed class MicrosoftAuthException : Exception
{
    public MicrosoftAuthErrorKind Kind { get; }

    public MicrosoftAuthException(MicrosoftAuthErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }
}
