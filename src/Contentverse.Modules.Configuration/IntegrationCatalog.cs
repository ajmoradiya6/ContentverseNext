using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public static class IntegrationCatalog
{
    public static IReadOnlyList<IntegrationProviderDescriptor> All { get; } =
    [
        new("cloud-storage", "Cloud storage", "Storage and capture",
            "Browse approved S3, Azure Blob, Google Cloud, SharePoint, Box, and SFTP catalogs through governed Capture.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.ServiceAccount, "/cloud-import",
            ["Secure catalog browsing", "Capture handoff", "Durable schedules"]),
        new("microsoft-365", "Microsoft 365", "Workplace",
            "Import SharePoint and OneDrive libraries through governed Capture and reuse the Graph foundation for workplace clients.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["SharePoint libraries", "OneDrive folders", "Graph delta synchronization"]),
        new("microsoft-teams", "Microsoft Teams", "Workplace",
            "Share governed document links and workflow activity with an approved Teams channel.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Governed document sharing", "Workflow notifications", "Teams and channel discovery", "Contentverse tab"]),
        new("email-ingestion", "Email ingestion", "Storage and capture",
            "Monitor approved Microsoft 365 folders and preserve original EML messages and attachments through Capture.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Microsoft Graph folders", "EML and attachment capture", "Retry and duplicate protection"]),
        new("gmail-ingestion", "Gmail ingestion", "Storage and capture",
            "Monitor an approved Gmail or Google Workspace label and preserve original EML messages and attachments through Capture.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Gmail labels", "EML and attachment capture", "History synchronization"]),
        new("docusign", "DocuSign", "Electronic signature",
            "Send workflow documents for signature and return signed versions and evidence to Contentverse.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Workflow send", "Signed version return", "Evidence and status"]),
        new("salesforce", "Salesforce", "CRM and ERP",
            "Relate governed documents to accounts, contacts, opportunities, and cases without duplicating business context.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Record context", "Document filing", "Workflow status"]),
        new("hubspot", "HubSpot", "CRM and ERP",
            "Associate governed Contentverse document links with HubSpot companies, contacts, deals, and tickets.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["CRM record context", "Governed document links", "Workflow status snapshot"]),
        new("sap", "SAP", "CRM and ERP",
            "Connect invoice and purchasing documents to SAP business objects and governed approval workflows.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.ServiceAccount, null,
            ["Invoice intake", "Business-object links", "Approval status"]),
        new("quickbooks-online", "QuickBooks Online", "Accounting and ERP",
            "Send approved supplier invoices to QuickBooks Online as bills and synchronize their payment state.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Approved bill submission", "Vendor and account lookup", "Payment-status synchronization"]),
        new("business-central", "Microsoft Dynamics 365 Business Central", "Accounting and ERP",
            "Post approved supplier invoices to Business Central and synchronize their payable status.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Approved purchase invoices", "Vendor and G/L account lookup", "Payment-status synchronization"]),
        new("netsuite", "Oracle NetSuite", "Accounting and ERP",
            "Create approved vendor bills in NetSuite and synchronize their accounts-payable status.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Approved vendor bills", "Vendor and expense-account lookup", "Payment-status synchronization"]),
        new("xero", "Xero Accounting", "Accounting and ERP",
            "Create approved accounts-payable bills through a Xero Custom Connection and synchronize their payment state.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Approved accounts-payable bills", "Supplier and expense-account lookup", "Payment-status synchronization"]),
        new("sage-intacct", "Sage Intacct", "Accounting and ERP",
            "Create approved AP bills in Sage Intacct and synchronize their payable state.",IntegrationAvailability.Available,IntegrationAuthenticationMode.ServiceAccount,null,
            ["Approved AP bills", "Vendor and GL account lookup", "Multi-entity posting", "Payment-status synchronization"]),
        new("workflow-http", "Workflow HTTP adapter", "Automation",
            "Expose explicitly allowlisted HTTPS operations to Integration Action and Webhook/API Call nodes through durable provider-neutral jobs.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.ApiKey, null,
            ["Allowlisted operations", "Managed credentials", "Synchronous or capability callback results", "Governed response mapping"]),
        new(ReferenceInsuranceSandboxSettings.ProviderCode, "Reference insurance sandbox", "Automation",
            "Run the canonical insurance operations against deterministic synthetic data for demonstrations, development, and acceptance testing.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.None, null,
            ["Synthetic policies and claims", "Deterministic idempotency", "Canonical insurance contract", "No real financial actions"]),
        new("power-automate", "Power Automate", "Automation",
            "Expose governed triggers and actions so customers can connect approved business processes without custom point-to-point code.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.WebhookSecret, null,
            ["Signed document triggers", "Workflow and task triggers", "Governed document actions"]),
        new("adobe-sign", "Adobe Acrobat Sign", "Electronic signature",
            "Send governed workflow documents through Adobe Acrobat Sign and return completed agreements and audit evidence.",
            IntegrationAvailability.Available, IntegrationAuthenticationMode.OAuth2, null,
            ["Workflow send", "Signed version return", "Evidence and status"])
    ];

    public static IntegrationProviderDescriptor? Find(string providerCode) =>
        All.FirstOrDefault(value => string.Equals(value.ProviderCode, providerCode, StringComparison.OrdinalIgnoreCase));
}

public static class IntegrationConnectionValidator
{
    private static readonly string[] SensitiveKeyParts =
        ["secret", "password", "token", "credential", "privatekey", "apikey"];
    private static readonly HashSet<string> NonSecretConfigurationKeys = new(StringComparer.OrdinalIgnoreCase)
        { "credentialMode", "credentialJsonProperty", "apiKeyHeaderName" };

    public static IReadOnlyList<string> Validate(SaveIntegrationConnectionCommand value)
    {
        var errors = new List<string>();
        var provider = IntegrationCatalog.Find(value.ProviderCode);
        if (provider is null) errors.Add("Select a supported integration provider.");
        else if (provider.Availability != IntegrationAvailability.Available &&
                 value.Status == IntegrationConnectionStatus.Active)
            errors.Add("This provider cannot be activated until its provider worker is deployed.");
        if (value.ProviderCode.Equals(EmailIngestionSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Microsoft Graph email ingestion requires OAuth 2.0.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Microsoft Graph OAuth credential before activation.");
            errors.AddRange(EmailIngestionSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(GmailIngestionSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Gmail ingestion requires OAuth 2.0.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Gmail OAuth credential before activation.");
            errors.AddRange(GmailIngestionSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(Microsoft365DriveSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Microsoft 365 integration requires OAuth 2.0.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Microsoft Graph OAuth credential before activation.");
            errors.AddRange(Microsoft365DriveSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(MicrosoftTeamsSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Microsoft Teams requires Microsoft Entra OAuth 2.0.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Microsoft Teams credential before activation.");
            errors.AddRange(MicrosoftTeamsSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(DocuSignSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("DocuSign requires OAuth 2.0 JWT authentication.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed DocuSign JWT credential before activation.");
            errors.AddRange(DocuSignSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(AdobeSignSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Adobe Acrobat Sign requires OAuth 2.0 authentication.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Adobe Acrobat Sign OAuth credential before activation.");
            errors.AddRange(AdobeSignSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(SalesforceSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("Salesforce requires OAuth 2.0 client credentials.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Salesforce connected-app credential before activation.");
            errors.AddRange(SalesforceSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(HubSpotSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("HubSpot requires OAuth 2.0 authentication.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed HubSpot OAuth credential before activation.");
            errors.AddRange(HubSpotSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(QuickBooksOnlineSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
                errors.Add("QuickBooks Online requires OAuth 2.0 accounting access.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed QuickBooks Online OAuth credential before activation.");
            errors.AddRange(QuickBooksOnlineSettings.Validate(value.Settings, out _));
        }
        if(value.ProviderCode.Equals(BusinessCentralSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
        {
            if(value.AuthenticationMode!=IntegrationAuthenticationMode.OAuth2)errors.Add("Business Central requires Microsoft Entra OAuth 2.0.");
            if(value.Status==IntegrationConnectionStatus.Active&&string.IsNullOrWhiteSpace(value.SecretReference))errors.Add("Select a managed Business Central application credential before activation.");
            errors.AddRange(BusinessCentralSettings.Validate(value.Settings,out _));
        }
        if(value.ProviderCode.Equals(NetSuiteSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
        {
            if(value.AuthenticationMode!=IntegrationAuthenticationMode.OAuth2)errors.Add("NetSuite requires OAuth 2.0 machine-to-machine authentication.");
            if(value.Status==IntegrationConnectionStatus.Active&&string.IsNullOrWhiteSpace(value.SecretReference))errors.Add("Select a managed NetSuite certificate credential before activation.");
            errors.AddRange(NetSuiteSettings.Validate(value.Settings,out _));
        }
        if(value.ProviderCode.Equals(XeroSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
        {
            if(value.AuthenticationMode!=IntegrationAuthenticationMode.OAuth2)errors.Add("Xero requires an OAuth 2.0 Custom Connection.");
            if(value.Status==IntegrationConnectionStatus.Active&&string.IsNullOrWhiteSpace(value.SecretReference))errors.Add("Select a managed Xero Custom Connection credential before activation.");
            errors.AddRange(XeroSettings.Validate(value.Settings,out _));
        }
        if(value.ProviderCode.Equals(SageIntacctSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
        {if(value.AuthenticationMode!=IntegrationAuthenticationMode.ServiceAccount)errors.Add("Sage Intacct requires a managed Web Services account.");if(value.Status==IntegrationConnectionStatus.Active&&string.IsNullOrWhiteSpace(value.SecretReference))errors.Add("Select a managed Sage Intacct Web Services credential before activation.");errors.AddRange(SageIntacctSettings.Validate(value.Settings,out _));}
        if (value.ProviderCode.Equals(SapSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.ServiceAccount)
                errors.Add("SAP requires a centrally managed service account.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed SAP service-account credential before activation.");
            errors.AddRange(SapSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(PowerAutomateSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.WebhookSecret)
                errors.Add("Power Automate requires a managed webhook secret.");
            if (value.Status == IntegrationConnectionStatus.Active && string.IsNullOrWhiteSpace(value.SecretReference))
                errors.Add("Select a managed Power Automate webhook secret before activation.");
            errors.AddRange(PowerAutomateSettings.Validate(value.Settings, out _));
        }
        if (value.ProviderCode.Equals(ReferenceInsuranceSandboxSettings.ProviderCode,
                StringComparison.OrdinalIgnoreCase))
        {
            if (value.AuthenticationMode != IntegrationAuthenticationMode.None)
                errors.Add("The reference insurance sandbox does not accept credentials.");
            if (value.SecretReference is not null)
                errors.Add("The reference insurance sandbox cannot use a managed secret.");
            if (!string.Equals(value.EndpointUri, ReferenceInsuranceSandboxSettings.EndpointUri,
                    StringComparison.Ordinal))
                errors.Add("The reference insurance sandbox endpoint is managed by Contentverse.");
        }
        if (string.IsNullOrWhiteSpace(value.DisplayName) || value.DisplayName.Trim().Length > 160)
            errors.Add("Display name is required and cannot exceed 160 characters.");
        if (value.EndpointUri is not null &&
            (!Uri.TryCreate(value.EndpointUri, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps))
            errors.Add("Endpoint URL must be an absolute HTTPS address.");
        if (value.AuthenticationMode != IntegrationAuthenticationMode.None &&
            string.IsNullOrWhiteSpace(value.SecretReference) && value.AuthenticationMode != IntegrationAuthenticationMode.OAuth2)
            errors.Add("Select a centrally managed secret reference for this authentication mode.");
        if (value.Settings.ValueKind is not JsonValueKind.Object)
            errors.Add("Integration settings must be a JSON object.");
        else
        {
            if (ContainsSensitiveSetting(value.Settings))
                errors.Add("Credentials cannot be stored in integration settings; use a secret reference.");
            if (value.Settings.GetRawText().Length > 32_768)
                errors.Add("Integration settings cannot exceed 32 KB.");
            var hasWorkflowOperations = value.Settings.TryGetProperty(
                    "workflowOperations", out var workflowOperations)
                && workflowOperations.ValueKind == JsonValueKind.Object
                && workflowOperations.EnumerateObject().Any();
            if (hasWorkflowOperations && value.EndpointUri is not null
                && (!Uri.TryCreate(value.EndpointUri, UriKind.Absolute, out var workflowEndpoint)
                    || workflowEndpoint.Scheme != Uri.UriSchemeHttps
                    || !string.IsNullOrEmpty(workflowEndpoint.UserInfo)
                    || !string.IsNullOrEmpty(workflowEndpoint.Query)
                    || !string.IsNullOrEmpty(workflowEndpoint.Fragment)
                    || value.EndpointUri.Length > 2_048))
                errors.Add("Workflow operation endpoints must be bounded HTTPS base addresses without embedded credentials, query strings, or fragments.");
            errors.AddRange(WorkflowIntegrationOperationSettings.Validate(
                value.Settings, value.AuthenticationMode,
                value.Status == IntegrationConnectionStatus.Active,
                !string.IsNullOrWhiteSpace(value.EndpointUri)));
            if (value.Status == IntegrationConnectionStatus.Active
                && value.AuthenticationMode != IntegrationAuthenticationMode.None
                && string.IsNullOrWhiteSpace(value.SecretReference)
                && hasWorkflowOperations)
                errors.Add("Active Workflow operations require a centrally managed secret reference for this authentication mode.");
        }
        return errors;
    }

    private static bool ContainsSensitiveSetting(JsonElement value)
    {
        foreach (var property in value.EnumerateObject())
        {
            var normalized = property.Name.Replace("_", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
            if (!NonSecretConfigurationKeys.Contains(property.Name)
                && SensitiveKeyParts.Any(normalized.Contains)) return true;
            if (property.Value.ValueKind == JsonValueKind.Object && ContainsSensitiveSetting(property.Value)) return true;
            if (property.Value.ValueKind == JsonValueKind.Array && property.Value.EnumerateArray()
                    .Any(item => item.ValueKind == JsonValueKind.Object && ContainsSensitiveSetting(item))) return true;
        }
        return false;
    }
}
