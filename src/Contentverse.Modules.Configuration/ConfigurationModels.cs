using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public enum ConfigurationScope { Deployment, Tenant, Room }
public enum ConfigurationValueType { String, Integer, Boolean, Json }
public enum RoomDataIsolationMode { SharedDatabase, DedicatedDatabase }
public enum RoomStatus { Active, Disabled, Migrating, Archived }
public enum EmailSecurityMode { None, StartTls, Tls }
public enum DeploymentStatus { Active, Disabled }

public sealed class ConfigurationConcurrencyException(string message) : InvalidOperationException(message);

public sealed record DeploymentRecord(
    string DeploymentId,
    string TenantId,
    string DisplayName,
    string DeploymentMode,
    DeploymentStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveDeploymentCommand(
    string DeploymentId,
    string TenantId,
    string DisplayName,
    string DeploymentMode,
    DeploymentStatus Status);

public sealed record SecretReferenceRecord(
    string SecretReference,
    string TenantId,
    string Provider,
    string Locator,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveSecretReferenceCommand(
    string SecretReference,
    string TenantId,
    string Provider,
    string Locator);

public sealed record RoomRecord(
    Guid RoomId,
    string TenantId,
    string DeploymentId,
    string RoomCode,
    string DisplayName,
    string? Description,
    RoomDataIsolationMode DataIsolationMode,
    string? DatabaseProvider,
    string? DatabaseHost,
    int? DatabasePort,
    string? DatabaseName,
    string? ConnectionSecretReference,
    RoomStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveRoomCommand(
    Guid? RoomId,
    string TenantId,
    string DeploymentId,
    string RoomCode,
    string DisplayName,
    string? Description,
    RoomDataIsolationMode DataIsolationMode,
    string? DatabaseProvider,
    string? DatabaseHost,
    int? DatabasePort,
    string? DatabaseName,
    string? ConnectionSecretReference,
    RoomStatus Status);

public sealed record ResolvedConfigurationValue(
    string SettingKey,
    ConfigurationValueType ValueType,
    JsonElement? Value,
    string? SecretReference,
    ConfigurationScope? SourceScope,
    long Version,
    DateTimeOffset? UpdatedAt);

public sealed record ConfigurationDefinitionRecord(
    string SettingKey,
    string Section,
    string DisplayName,
    string? Description,
    ConfigurationValueType ValueType,
    bool AllowDeploymentOverride,
    bool AllowTenantOverride,
    bool AllowRoomOverride,
    bool AllowUserOverride,
    bool AllowUserRoomOverride,
    bool IsSecret,
    JsonElement? DefaultValue,
    JsonElement Validation);

public sealed record SaveConfigurationValueCommand(
    string SettingKey,
    string TenantId,
    ConfigurationScope Scope,
    string? DeploymentId,
    Guid? RoomId,
    JsonElement? Value,
    string? SecretReference,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record ResetConfigurationValueCommand(
    string SettingKey,
    string TenantId,
    ConfigurationScope Scope,
    string? DeploymentId,
    Guid? RoomId,
    long? ExpectedVersion,
    string ChangedBy);

public sealed record ConfigurationHistoryEntry(
    Guid HistoryId,
    string SettingKey,
    ConfigurationScope Scope,
    string? DeploymentId,
    Guid? RoomId,
    JsonElement? OldValue,
    JsonElement? NewValue,
    string? OldSecretReference,
    string? NewSecretReference,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);

public sealed record EmailProfile(
    Guid EmailProfileId,
    string TenantId,
    string ProfileCode,
    string DisplayName,
    string SmtpHost,
    int SmtpPort,
    EmailSecurityMode SecurityMode,
    string? Username,
    string? PasswordSecretReference,
    string SenderAddress,
    string SenderName,
    bool IsEnabled,
    bool IsTenantDefault,
    long Version,
    DateTimeOffset UpdatedAt);

public sealed record SaveEmailProfileCommand(
    string TenantId,
    string ProfileCode,
    string DisplayName,
    string SmtpHost,
    int SmtpPort,
    EmailSecurityMode SecurityMode,
    string? Username,
    string? PasswordSecretReference,
    string SenderAddress,
    string SenderName,
    bool IsEnabled,
    bool IsTenantDefault,
    long? ExpectedVersion,
    string UpdatedBy);
