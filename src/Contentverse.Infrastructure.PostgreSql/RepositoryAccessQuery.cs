using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

internal static class RepositoryAccessQuery
{
    public const string DocumentReadPredicate = """
        @access_product_eligible AND repository_has_permission(
            d.tenant_id, d.room_id, d.folder_id,
            @access_canonical_user_id, @access_external_groups,
            'document.read')
        """;

    public const string FolderBrowsePredicate = """
        repository_has_permission(
            f.tenant_id, f.room_id, f.folder_id,
            @access_canonical_user_id, @access_external_groups,
            'repository.browse')
        """;

    public static void AddParameters(NpgsqlCommand command, DocumentAccessPrincipal? principal)
    {
        command.Parameters.AddWithValue("apply_repository_access", principal is not null);
        command.Parameters.AddWithValue(
            "access_canonical_user_id", NpgsqlDbType.Uuid,
            (object?)principal?.CanonicalUserId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "access_external_groups", NpgsqlDbType.Array | NpgsqlDbType.Text,
            principal?.ExternalGroups?.ToArray() ?? []);
        command.Parameters.AddWithValue("access_product_eligible", principal?.CanViewDocuments is true);
    }
}
