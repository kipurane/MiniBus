using MiniBus.Core.Recoverability;

namespace MiniBus.Core.ClaimCheck;

public sealed class MiniBusInvalidClaimCheckReferenceException : MiniBusClaimCheckException, IMiniBusPermanentFailure
{
    public MiniBusInvalidClaimCheckReferenceException(string message)
        : base(message)
    {
    }
}
