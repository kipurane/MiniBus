using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Processing.Pipeline;

internal sealed class ReceivedMetadataValidationBehavior : IMiniBusProcessingBehavior
{
    public Task InvokeAsync(
        MiniBusProcessingContext context,
        MiniBusProcessingDelegate next,
        CancellationToken cancellationToken)
    {
        Validate(context);
        return next(context, cancellationToken);
    }

    public static void Validate(MiniBusProcessingContext context)
    {
        RecoverabilityDecisionMaker.ValidateRetryHeaders(context.Headers);
        if (context.Headers.TryGetValue(MiniBusClaimCheckHeaderNames.Enabled, out var flag))
        {
            if (!bool.TryParse(flag, out var enabled))
            {
                throw new MiniBusInvalidClaimCheckReferenceException("MiniBus claim-check flag is invalid.");
            }

            if (enabled)
            {
                context.ClaimCheck = MiniBusClaimCheckReferenceReader.Read(context.Headers);
            }
        }
    }
}
