namespace Contentverse.Modules.Forms;

public interface IFormRepository
{
    ValueTask<IReadOnlyList<FormSummary>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition?> FindAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition> CreateAsync(CreateFormCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition> SaveDraftAsync(SaveFormDraftCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition> DuplicateAsync(DuplicateFormCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FormTemplateSummary>> ListTemplatesAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<FormTemplateSummary> SaveAsTemplateAsync(SaveFormTemplateCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition> CreateFromTemplateAsync(CreateFormFromTemplateCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormDefinition> ArchiveAsync(ArchiveFormCommand command, CancellationToken cancellationToken = default);
    ValueTask<PublishedFormResult> PublishAsync(PublishFormCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormPublicationDistribution?> FindDistributionAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    ValueTask<FormPublicationDistribution> RotatePublicationKeyAsync(RotateFormPublicationKeyCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormPublicationDistribution> SaveEmbedOriginsAsync(SaveFormEmbedOriginsCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormPdfTemplate?> FindPdfTemplateAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    ValueTask<FormPdfTemplateStorageLocator?> FindPdfTemplateStorageAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    ValueTask<FormPdfTemplateChange> SavePdfTemplateAsync(SaveFormPdfTemplateCommand command, CancellationToken cancellationToken = default);
    ValueTask MarkPdfTemplateObjectDeletedAsync(string tenantId, Guid objectId, CancellationToken cancellationToken = default);
}
