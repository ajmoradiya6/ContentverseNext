using System.Text.Json;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Identity;
using Xunit;

namespace Contentverse.Modules.Forms.Tests;

public sealed class FormDefinitionValidatorTests
{
    [Fact]
    public void Create_accepts_blank_web_form()
    {
        FormDefinitionValidator.Validate(new CreateFormCommand(
            "tenant-one", "property-claim", "Property claim", null, FormStartMode.BlankWeb, "user-one"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("contains spaces")]
    [InlineData("unsafe/path")]
    public void Create_rejects_invalid_code(string code)
    {
        Assert.Throws<FormValidationException>(() => FormDefinitionValidator.Validate(new CreateFormCommand(
            "tenant-one", code, "Property claim", null, FormStartMode.BlankWeb, "user-one")));
    }

    [Fact]
    public void Generic_create_requires_a_selected_template_for_template_mode()
    {
        var error = Assert.Throws<FormValidationException>(() => FormDefinitionValidator.Validate(new CreateFormCommand(
            "tenant-one", "property-claim", "Property claim", null, FormStartMode.Template, "user-one")));
        Assert.Equal("TemplateSelectionRequired", error.Code);
    }

    [Fact]
    public void Save_requires_supported_provider_neutral_json_objects()
    {
        using var definition = JsonDocument.Parse("""{"schemaVersion":"1.0","title":"Property claim","pages":[],"rules":[]}""");
        using var empty = JsonDocument.Parse("{}");
        FormDefinitionValidator.Validate(new SaveFormDraftCommand(
            "tenant-one", Guid.NewGuid(), "Property claim", null, "1.0",
            definition.RootElement, empty.RootElement, empty.RootElement, 1, 1, "user-one"));
    }

    [Fact]
    public void Initial_pdf_definition_records_awaiting_template_without_provider_payload()
    {
        using var definition = FormDefinitionValidator.CreateInitialDefinition("Application", FormStartMode.UploadPdf);
        Assert.Equal("AwaitingTemplate", definition.RootElement.GetProperty("pdfLayout").GetProperty("status").GetString());
        Assert.False(definition.RootElement.TryGetProperty("syncfusion", out _));
    }

    [Fact]
    public void Definition_hash_is_stable()
    {
        using var definition = JsonDocument.Parse("""{"schemaVersion":"1.0","pages":[]}""");
        Assert.Equal(FormDefinitionValidator.Hash(definition.RootElement), FormDefinitionValidator.Hash(definition.RootElement));
    }

    [Fact]
    public void Forms_permissions_are_fine_grained_with_tenant_admin_override()
    {
        Assert.True(User(FormPermissions.View).CanViewForms());
        Assert.False(User(FormPermissions.View).CanManageForms());
        Assert.True(User(FormPermissions.Manage).CanManageForms());
        Assert.True(User(IdentityPermissions.TenantAdmin).CanManageForms());
        Assert.False(User().CanViewForms());
    }

    [Fact]
    public void Schema_accepts_supported_fields_and_bounded_rule()
    {
        using var definition = JsonDocument.Parse("""
            {
              "schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim details","elements":[
                {"elementKey":"hasDamage","kind":"yesNo","label":"Is there damage?","required":true},
                {"elementKey":"damageDetails","kind":"longText","label":"Damage details","required":false}
              ]}],
              "rules":[{"ruleId":"showDamage","targetElementKey":"damageDetails","effect":"Show","combinator":"And","conditions":[{"sourceElementKey":"hasDamage","operator":"Equals","value":true}]}],
              "pdfLayout":null
            }
            """);
        Assert.True(FormSchemaRegistry.Validate(definition.RootElement).IsValid);
    }

    [Fact]
    public void Schema_rejects_duplicate_keys_unsupported_kinds_and_invalid_rule_sources()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"same","kind":"shortText","label":"One"},
              {"elementKey":"same","kind":"arbitraryHtml","label":"Two"}
            ]}],"rules":[{"ruleId":"bad","targetElementKey":"same","effect":"Show","combinator":"And","conditions":[{"sourceElementKey":"missing","operator":"Equals","value":"x"}]}]}
            """);
        var result = FormSchemaRegistry.Validate(definition.RootElement);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "StableKeyDuplicate");
        Assert.Contains(result.Issues, issue => issue.Code == "ElementKindUnsupported");
        Assert.Contains(result.Issues, issue => issue.Code == "RuleSourceInvalid");
    }

    [Fact]
    public void Save_rejects_schema_bypass_even_when_json_is_an_object()
    {
        using var definition = JsonDocument.Parse("""{"schemaVersion":"1.0","title":"Unsafe","pages":[{"pageKey":"page","title":"Page","elements":[{"elementKey":"html","kind":"html","label":"HTML"}]}],"rules":[]}""");
        using var empty = JsonDocument.Parse("{}");
        Assert.Throws<FormValidationException>(() => FormDefinitionValidator.Validate(new SaveFormDraftCommand(
            "tenant-one", Guid.NewGuid(), "Unsafe", null, "1.0", definition.RootElement,
            empty.RootElement, empty.RootElement, 1, 1, "user-one")));
    }

    [Fact]
    public void Server_rule_evaluator_controls_visibility_and_required_state()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"hasDamage","kind":"yesNo","label":"Damage?","required":true},
              {"elementKey":"details","kind":"longText","label":"Details","required":false}
            ]}],"rules":[
              {"ruleId":"showDetails","targetElementKey":"details","effect":"Show","combinator":"And","conditions":[{"sourceElementKey":"hasDamage","operator":"Equals","value":true}]},
              {"ruleId":"requireDetails","targetElementKey":"details","effect":"Required","combinator":"And","conditions":[{"sourceElementKey":"hasDamage","operator":"Equals","value":true}]}
            ]}
            """);
        using var yes = JsonDocument.Parse("""{"hasDamage":true}""");
        using var no = JsonDocument.Parse("""{"hasDamage":false}""");
        var visible = FormRuleEvaluator.Evaluate(definition.RootElement, yes.RootElement)["details"];
        var hidden = FormRuleEvaluator.Evaluate(definition.RootElement, no.RootElement)["details"];
        Assert.True(visible.Visible);
        Assert.True(visible.Required);
        Assert.False(hidden.Visible);
        Assert.False(hidden.Required);
    }

    [Fact]
    public void Schema_registry_only_migrates_registered_versions()
    {
        using var current = JsonDocument.Parse("""{"schemaVersion":"1.0"}""");
        using var future = JsonDocument.Parse("""{"schemaVersion":"2.0"}""");
        Assert.Equal("1.0", FormSchemaRegistry.MigrateToCurrent(current.RootElement).GetProperty("schemaVersion").GetString());
        Assert.Throws<FormValidationException>(() => FormSchemaRegistry.MigrateToCurrent(future.RootElement));
    }

    [Fact]
    public void Schema_rejects_invalid_field_validation_settings()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"amount","kind":"number","label":"Amount","validation":{"minimum":100,"maximum":10}},
              {"elementKey":"phone","kind":"phone","label":"Phone","validation":{"pattern":"["}}
            ]}],"rules":[]}
            """);
        var result = FormSchemaRegistry.Validate(definition.RootElement);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "FieldValidationRangeInvalid");
        Assert.Contains(result.Issues, issue => issue.Code == "FieldValidationPatternInvalid");
    }

    [Fact]
    public void Pdf_layout_accepts_normalized_provider_neutral_placements()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"claimant","kind":"shortText","label":"Claimant"}
            ]}],"rules":[],"pdfLayout":{"status":"Ready","template":{"fileName":"claim.pdf","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","pageCount":2,"sourceFieldCount":0},"placements":[
              {"placementKey":"pdf_claimant","elementKey":"claimant","pageNumber":1,"bounds":{"x":0.1,"y":0.2,"width":0.4,"height":0.05}}
            ]}}
            """);
        Assert.True(FormSchemaRegistry.Validate(definition.RootElement).IsValid);
    }

    [Fact]
    public void Pdf_replacement_marks_out_of_range_placements_for_review_without_losing_them()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"claimant","kind":"shortText","label":"Claimant"}
            ]}],"rules":[],"pdfLayout":{"status":"Ready","template":{"fileName":"old.pdf","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","pageCount":3,"sourceFieldCount":0},"placements":[
              {"placementKey":"pdf_claimant","elementKey":"claimant","pageNumber":3,"bounds":{"x":0.1,"y":0.2,"width":0.4,"height":0.05}}
            ]}}
            """);
        var replaced = FormPdfDefinition.AttachTemplate(definition.RootElement, "new.pdf",
            new string('b', 64), 1, 0);
        var result = FormSchemaRegistry.Validate(replaced);
        Assert.True(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "PdfPlacementPageMissing" && issue.Severity == FormSchemaIssueSeverity.Warning);
        Assert.Equal("NeedsReview", replaced.GetProperty("pdfLayout").GetProperty("status").GetString());
    }

    private static ApplicationUser User(params string[] permissions) =>
        new("user-one", "tenant-one", "User", "user@example.test", true,
            new HashSet<string>(), new HashSet<string>(), new HashSet<ExternalIdentity>())
        { Permissions = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase) };
}
