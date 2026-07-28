namespace Contentverse.Modules.FeatureFlags;

public interface IFeatureFlagEvaluator
{
    ValueTask<FeatureFlagDecision> IsEnabledAsync(
        string featureName,
        CancellationToken cancellationToken = default);
}
