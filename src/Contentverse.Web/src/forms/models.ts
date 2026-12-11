export type FormElementKind =
  | 'shortText' | 'longText' | 'number' | 'currency' | 'date' | 'dateTime' | 'email' | 'phone'
  | 'dropdown' | 'radioGroup' | 'checkboxGroup' | 'yesNo' | 'fileUpload' | 'signature' | 'initials'
  | 'consent' | 'heading' | 'instructions' | 'section' | 'pageBreak'

export interface FormChoiceOption { value: string; label: string }
export interface FormElementValidation { minimum?: number; maximum?: number; minimumLength?: number; maximumLength?: number; pattern?: string }
export interface FormUploadSettings { maximumFiles: number; maximumBytesPerFile: number; allowedMediaTypes: string[] }
export interface FormElement {
  elementKey: string
  kind: FormElementKind
  label: string
  content?: string
  required?: boolean
  helpText?: string
  placeholder?: string
  options?: FormChoiceOption[]
  validation?: FormElementValidation
  upload?: FormUploadSettings
}
export interface FormPageDefinition { pageKey: string; title: string; description?: string; elements: FormElement[] }
export type FormRuleEffect = 'Show' | 'Hide' | 'Enable' | 'Disable' | 'Required' | 'Optional'
export type FormRuleOperator = 'Equals' | 'NotEquals' | 'IsEmpty' | 'IsNotEmpty' | 'Contains'
export interface FormRuleCondition { sourceElementKey: string; operator: FormRuleOperator; value?: unknown }
export interface FormRule { ruleId: string; targetElementKey: string; effect: FormRuleEffect; combinator: 'And' | 'Or'; conditions: FormRuleCondition[] }
export interface FormPdfBounds { x: number; y: number; width: number; height: number }
export interface FormPdfPlacement { placementKey: string; elementKey: string; pageNumber: number; bounds: FormPdfBounds; sourceFieldName?: string }
export interface FormPdfTemplateMetadata { fileName: string; sha256: string; pageCount: number; sourceFieldCount: number }
export interface FormPdfLayout { status: 'AwaitingTemplate' | 'Ready' | 'NeedsReview'; template?: FormPdfTemplateMetadata; placements?: FormPdfPlacement[] }
export interface CanonicalFormDefinition {
  schemaVersion: '1.0'
  title: string
  pages: FormPageDefinition[]
  rules: FormRule[]
  pdfLayout: null | FormPdfLayout
}
export interface FormSchemaIssue { code: string; path: string; message: string; severity: 'Error' | 'Warning' }
export interface FormSchemaValidationResult { isValid: boolean; issues: FormSchemaIssue[] }

export const inputKinds = new Set<FormElementKind>([
  'shortText', 'longText', 'number', 'currency', 'date', 'dateTime', 'email', 'phone', 'dropdown',
  'radioGroup', 'checkboxGroup', 'yesNo', 'fileUpload', 'signature', 'initials', 'consent',
])

export function normalizeDefinition(value: Record<string, unknown>, title: string): CanonicalFormDefinition {
  return {
    schemaVersion: '1.0',
    title: typeof value.title === 'string' ? value.title : title,
    pages: Array.isArray(value.pages) ? value.pages as FormPageDefinition[] : [],
    rules: Array.isArray(value.rules) ? value.rules as FormRule[] : [],
    pdfLayout: value.pdfLayout && typeof value.pdfLayout === 'object' ? value.pdfLayout as FormPdfLayout : null,
  }
}

export function allElements(value: CanonicalFormDefinition): FormElement[] { return value.pages.flatMap(page => page.elements) }
