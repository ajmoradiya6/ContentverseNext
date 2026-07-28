namespace Contentverse.Modules.Configuration;

public interface IDeploymentRepository
{
    ValueTask<IReadOnlyList<DeploymentRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<DeploymentRecord> SaveAsync(SaveDeploymentCommand command, CancellationToken cancellationToken = default);
}

public interface ISecretReferenceRepository
{
    ValueTask<IReadOnlyList<SecretReferenceRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<SecretReferenceRecord> SaveAsync(SaveSecretReferenceCommand command, CancellationToken cancellationToken = default);
}

public interface IRoomRepository
{
    ValueTask<IReadOnlyList<RoomRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<RoomRecord?> FindAsync(string tenantId, Guid roomId, CancellationToken cancellationToken = default);
    ValueTask<RoomRecord> SaveAsync(SaveRoomCommand command, CancellationToken cancellationToken = default);
}

public interface IConfigurationRepository
{
    ValueTask<IReadOnlyList<ConfigurationDefinitionRecord>> ListDefinitionsAsync(
        CancellationToken cancellationToken = default);

    ValueTask<ResolvedConfigurationValue?> ResolveAsync(
        string tenantId,
        string? deploymentId,
        Guid? roomId,
        string settingKey,
        CancellationToken cancellationToken = default);

    ValueTask<ResolvedConfigurationValue> SaveAsync(
        SaveConfigurationValueCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<bool> ResetAsync(
        ResetConfigurationValueCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ConfigurationHistoryEntry>> GetHistoryAsync(
        string tenantId,
        string settingKey,
        int limit,
        CancellationToken cancellationToken = default);
}

public interface IConfigurationResolver
{
    ValueTask<ResolvedConfigurationValue?> ResolveAsync(
        string tenantId,
        string? deploymentId,
        Guid? roomId,
        string settingKey,
        CancellationToken cancellationToken = default);

    void InvalidateTenant(string tenantId);
}

public interface IEmailProfileRepository
{
    ValueTask<IReadOnlyList<EmailProfile>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<EmailProfile?> GetEffectiveAsync(string tenantId, Guid? roomId, CancellationToken cancellationToken = default);
    ValueTask<EmailProfile> SaveAsync(SaveEmailProfileCommand command, CancellationToken cancellationToken = default);
    ValueTask AssignToRoomAsync(string tenantId, Guid roomId, Guid emailProfileId, string assignedBy, CancellationToken cancellationToken = default);
}
