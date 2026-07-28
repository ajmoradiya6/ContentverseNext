namespace Contentverse.Modules.Licensing;

public interface ILicenseAuthorizationDecisionRepository
{
    ValueTask SaveAsync(
        SeatAccessRequest request,
        SeatAccessDecision decision,
        CancellationToken cancellationToken = default);
}
