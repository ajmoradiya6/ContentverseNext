import {
  AlignLeft, Calendar, CheckSquare, ChevronDown, ChevronUp, CircleDot, DollarSign, FileUp,
  GripVertical, Hash, Heading, ListChecks, Mail, Minus, MousePointer2, PenLine, Plus, Redo2,
  Search, SeparatorHorizontal, TextCursorInput, Trash2, Type, Undo2,
} from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import type { LucideIcon } from 'lucide-react'
import { allElements, inputKinds } from './models'
import type { CanonicalFormDefinition, FormElement, FormElementKind, FormRule, FormRuleEffect, FormRuleOperator } from './models'

interface PaletteItem { kind: FormElementKind; label: string; group: string; icon: LucideIcon; defaults?: Partial<FormElement> }
const palette: PaletteItem[] = [
  { kind: 'shortText', label: 'Short text', group: 'Basic', icon: TextCursorInput },
  { kind: 'longText', label: 'Long text', group: 'Basic', icon: AlignLeft },
  { kind: 'number', label: 'Number', group: 'Basic', icon: Hash },
  { kind: 'currency', label: 'Currency', group: 'Basic', icon: DollarSign },
  { kind: 'date', label: 'Date', group: 'Basic', icon: Calendar },
  { kind: 'dateTime', label: 'Date/time', group: 'Basic', icon: Calendar },
  { kind: 'email', label: 'Email', group: 'Basic', icon: Mail },
  { kind: 'phone', label: 'Phone', group: 'Basic', icon: TextCursorInput },
  { kind: 'dropdown', label: 'Dropdown', group: 'Choice', icon: ChevronDown, defaults: { options: defaultOptions() } },
  { kind: 'radioGroup', label: 'Radio group', group: 'Choice', icon: CircleDot, defaults: { options: defaultOptions() } },
  { kind: 'checkboxGroup', label: 'Checkbox group', group: 'Choice', icon: ListChecks, defaults: { options: defaultOptions() } },
  { kind: 'yesNo', label: 'Yes / No', group: 'Choice', icon: CircleDot },
  { kind: 'fileUpload', label: 'File upload', group: 'Documents', icon: FileUp, defaults: { upload: uploadDefaults(1) } },
  { kind: 'fileUpload', label: 'Multiple files', group: 'Documents', icon: FileUp, defaults: { upload: uploadDefaults(10) } },
  { kind: 'signature', label: 'Signature', group: 'Agreement', icon: PenLine },
  { kind: 'initials', label: 'Initials', group: 'Agreement', icon: PenLine },
  { kind: 'consent', label: 'Consent checkbox', group: 'Agreement', icon: CheckSquare },
  { kind: 'heading', label: 'Heading', group: 'Layout', icon: Heading },
  { kind: 'instructions', label: 'Instructions', group: 'Layout', icon: Type, defaults: { content: 'Add instructions for the respondent.' } },
  { kind: 'section', label: 'Section', group: 'Layout', icon: SeparatorHorizontal },
  { kind: 'pageBreak', label: 'Page break', group: 'Layout', icon: Minus },
]

export function FormDesigner({ definition, readOnly, onChange, onPreview }: {
  definition: CanonicalFormDefinition
  readOnly: boolean
  onChange: (definition: CanonicalFormDefinition) => void
  onPreview: () => void
}) {
  const [selectedKey, setSelectedKey] = useState<string>()
  const [activePage, setActivePage] = useState(0)
  const [search, setSearch] = useState('')
  const [, refreshHistory] = useState(0)
  const undoStack = useRef<CanonicalFormDefinition[]>([])
  const redoStack = useRef<CanonicalFormDefinition[]>([])
  const selected = allElements(definition).find(element => element.elementKey === selectedKey)
  const filteredPalette = palette.filter(item => !search.trim() || item.label.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()))

  const commit = (next: CanonicalFormDefinition, remember = true) => {
    if (readOnly) return
    if (remember) { undoStack.current.push(structuredClone(definition)); redoStack.current = [] }
    onChange(next); refreshHistory(value => value + 1)
  }
  const undo = () => { const previous = undoStack.current.pop(); if (!previous) return; redoStack.current.push(structuredClone(definition)); onChange(previous); refreshHistory(value => value + 1) }
  const redo = () => { const next = redoStack.current.pop(); if (!next) return; undoStack.current.push(structuredClone(definition)); onChange(next); refreshHistory(value => value + 1) }

  const ensurePage = (value: CanonicalFormDefinition) => value.pages.length ? value : {
    ...value, pages: [{ pageKey: uniqueKey('page', value), title: 'Form details', elements: [] }],
  }
  const add = (item: PaletteItem, pageIndex = activePage) => {
    const base = ensurePage(definition)
    const targetIndex = Math.min(pageIndex, base.pages.length - 1)
    const key = uniqueKey(keyBase(item.kind), base)
    const element: FormElement = { elementKey: key, kind: item.kind, label: item.label, required: false, ...structuredClone(item.defaults || {}) }
    const pages = base.pages.map((page, index) => index === targetIndex ? { ...page, elements: [...page.elements, element] } : page)
    commit({ ...base, pages }); setActivePage(targetIndex); setSelectedKey(key)
  }
  const updateSelected = (patch: Partial<FormElement>) => {
    if (!selected) return
    commit({ ...definition, pages: definition.pages.map(page => ({ ...page, elements: page.elements.map(element => element.elementKey === selected.elementKey ? { ...element, ...patch } : element) })) })
  }
  const removeSelected = () => {
    if (!selected) return
    commit({ ...definition, pages: definition.pages.map(page => ({ ...page, elements: page.elements.filter(element => element.elementKey !== selected.elementKey) })), rules: definition.rules.filter(rule => rule.targetElementKey !== selected.elementKey && !rule.conditions.some(condition => condition.sourceElementKey === selected.elementKey)) })
    setSelectedKey(undefined)
  }
  const move = (direction: -1 | 1) => {
    if (!selected) return
    const pages = definition.pages.map(page => {
      const index = page.elements.findIndex(element => element.elementKey === selected.elementKey)
      if (index < 0 || index + direction < 0 || index + direction >= page.elements.length) return page
      const elements = [...page.elements]; [elements[index], elements[index + direction]] = [elements[index + direction], elements[index]]
      return { ...page, elements }
    }); commit({ ...definition, pages })
  }
  const addPage = () => {
    const index = definition.pages.length
    commit({ ...definition, pages: [...definition.pages, { pageKey: uniqueKey(`page${index + 1}`, definition), title: `Page ${index + 1}`, elements: [] }] }); setActivePage(index); setSelectedKey(undefined)
  }
  const removePage = () => {
    const current = definition.pages[activePage]
    if (!current || definition.pages.length <= 1) return
    const fieldCount = current.elements.length
    const detail = fieldCount ? ` It contains ${fieldCount} field${fieldCount === 1 ? '' : 's'}, which will also be deleted.` : ''
    if (!window.confirm(`Delete “${current.title || `Page ${activePage + 1}`}”?${detail}`)) return
    const removedKeys = new Set(current.elements.map(element => element.elementKey))
    const pages = definition.pages.filter((_, index) => index !== activePage)
    const rules = definition.rules.filter(rule => !removedKeys.has(rule.targetElementKey)
      && !rule.conditions.some(condition => removedKeys.has(condition.sourceElementKey)))
    commit({ ...definition, pages, rules })
    setActivePage(Math.min(activePage, pages.length - 1))
    setSelectedKey(undefined)
  }
  const updatePage = (patch: { title?: string; description?: string }) => commit({ ...definition, pages: definition.pages.map((page, index) => index === activePage ? { ...page, ...patch } : page) })

  useEffect(() => {
    const keyboard = (event: KeyboardEvent) => {
      const editable = event.target instanceof HTMLInputElement || event.target instanceof HTMLTextAreaElement || event.target instanceof HTMLSelectElement
      const modifier = event.ctrlKey || event.metaKey
      if (modifier && event.key.toLowerCase() === 'z') { event.preventDefault(); if (event.shiftKey) redo(); else undo() }
      else if (modifier && event.key.toLowerCase() === 'y') { event.preventDefault(); redo() }
      else if (!editable && event.key === 'Delete' && selectedKey) { event.preventDefault(); removeSelected() }
    }
    window.addEventListener('keydown', keyboard); return () => window.removeEventListener('keydown', keyboard)
  })

  const groups = useMemo(() => [...new Set(filteredPalette.map(item => item.group))], [filteredPalette])
  const page = definition.pages[activePage]
  return <div className="form-designer">
    <aside className="form-designer-palette" aria-label="Add form fields">
      <div className="form-designer-pane-heading"><div><strong>Add fields</strong><small>Select or drag onto the form</small></div></div>
      <label className="compact-search form-palette-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search fields" aria-label="Search form fields" /></label>
      <div className="form-palette-groups">{groups.map(group => <section key={group}><h3>{group}</h3>{filteredPalette.filter(item => item.group === group).map((item, index) => <button key={`${item.kind}-${index}`} draggable={!readOnly} onDragStart={event => event.dataTransfer.setData('text/form-kind', `${item.kind}:${item.label}`)} onClick={() => add(item)} disabled={readOnly}><item.icon size={16} aria-hidden="true" /><span>{item.label}</span><Plus size={13} aria-hidden="true" /></button>)}</section>)}</div>
    </aside>
    <section className="form-designer-workspace">
      <div className="form-designer-toolbar">
        <div><button className="icon-button" onClick={undo} disabled={readOnly || !undoStack.current.length} aria-label="Undo"><Undo2 size={15} /></button><button className="icon-button" onClick={redo} disabled={readOnly || !redoStack.current.length} aria-label="Redo"><Redo2 size={15} /></button><span><MousePointer2 size={14} />Select a field to edit</span></div>
        <button className="button button--small" onClick={onPreview}>Preview form</button>
      </div>
      <div className="form-page-tabs"><div className="form-page-tab-list" role="tablist" aria-label="Form pages">{definition.pages.map((item, index) => <button id={'designer-page-tab-'+item.pageKey} role="tab" aria-selected={activePage === index} aria-controls={'designer-page-panel-'+item.pageKey} tabIndex={activePage===index?0:-1} className={activePage === index ? 'is-active' : ''} onKeyDown={event=>rovingKey(event,'[role="tab"]')} onClick={() => { setActivePage(index); setSelectedKey(undefined) }} key={item.pageKey}>{item.title || `Page ${index + 1}`}</button>)}</div><button onClick={addPage} disabled={readOnly}><Plus size={13} aria-hidden="true" />Page</button><button className="form-page-delete" onClick={removePage} disabled={readOnly || definition.pages.length <= 1} aria-label="Delete selected page" title={definition.pages.length <= 1 ? 'A form must contain at least one page' : `Delete ${page?.title || `Page ${activePage + 1}`}`}><Trash2 size={13} aria-hidden="true" />Delete page</button></div>
      <div className="form-canvas-wrap" role="tabpanel" id={page?'designer-page-panel-'+page.pageKey:undefined} aria-labelledby={page?'designer-page-tab-'+page.pageKey:undefined} tabIndex={0}>
        <div className="form-canvas" onDragOver={event => event.preventDefault()} onDrop={event => { const raw = event.dataTransfer.getData('text/form-kind'); const [kind, label] = raw.split(':'); const item = palette.find(value => value.kind === kind && value.label === label); if (item) add(item) }}>
          {page ? <><header><input value={page.title} disabled={readOnly} aria-label="Page title" onChange={event => updatePage({ title: event.target.value })} /><textarea value={page.description || ''} disabled={readOnly} aria-label="Page description" placeholder="Optional page description" onChange={event => updatePage({ description: event.target.value })} /></header>
            <div className="form-canvas-fields">{page.elements.length ? page.elements.map((element, index) => <CanvasField key={element.elementKey} element={element} selected={selectedKey === element.elementKey} onSelect={() => setSelectedKey(element.elementKey)} onMove={direction => { setSelectedKey(element.elementKey); moveAt(definition, activePage, index, direction, commit) }} />) : <div className="form-canvas-empty"><FileUp size={25} /><strong>Start building this form</strong><span>Add a field from the left. Fields can be reordered with the accessible controls.</span></div>}</div></>
            : <div className="form-canvas-empty"><Plus size={25} /><strong>Add the first page</strong><button className="button button--primary" onClick={addPage}>Add page</button></div>}
        </div>
      </div>
    </section>
    <aside className="form-designer-properties" aria-label="Field settings">
      <div className="form-designer-pane-heading"><div><strong>{selected ? 'Field settings' : 'Form settings'}</strong><small>{selected ? selected.elementKey : 'Select a field to edit it'}</small></div></div>
      {selected ? <FieldProperties element={selected} all={allElements(definition)} rules={definition.rules.filter(rule => rule.targetElementKey === selected.elementKey)} readOnly={readOnly} onChange={updateSelected} onDelete={removeSelected} onMove={move} onRulesChange={rules => commit({ ...definition, rules: [...definition.rules.filter(rule => rule.targetElementKey !== selected.elementKey), ...rules] })} />
        : <div className="form-properties-empty"><MousePointer2 size={23} /><strong>No field selected</strong><span>Select a field on the canvas to configure its label, validation, options, and rules.</span></div>}
    </aside>
  </div>
}

function CanvasField({ element, selected, onSelect, onMove }: { element: FormElement; selected: boolean; onSelect: () => void; onMove: (direction: -1 | 1) => void }) {
  return <article className={`form-canvas-field${selected ? ' is-selected' : ''}`}>
    <GripVertical size={15} aria-hidden="true" /><button type="button" className="form-canvas-field-select" aria-pressed={selected} onClick={onSelect}><span><strong>{element.label}</strong><small>{element.kind} · {element.required ? 'Required' : 'Optional'}</small><FieldPlaceholder element={element} /></span></button><span className="form-canvas-field-actions"><button className="icon-button" onClick={() => onMove(-1)} aria-label={`Move ${element.label} up`}><ChevronUp size={13} /></button><button className="icon-button" onClick={() => onMove(1)} aria-label={`Move ${element.label} down`}><ChevronDown size={13} /></button></span>
  </article>
}

function FieldPlaceholder({ element }: { element: FormElement }) {
  if (element.kind === 'heading' || element.kind === 'section') return <span className="canvas-static-preview">{element.label}</span>
  if (element.kind === 'instructions') return <span className="canvas-static-preview">{element.content}</span>
  if (element.kind === 'pageBreak') return <hr />
  if (element.kind === 'radioGroup' || element.kind === 'checkboxGroup') return <span className="canvas-choice-preview">{element.options?.map(option => <i key={option.value}><CircleDot size={11} />{option.label}</i>)}</span>
  return <span className="canvas-input-preview">{element.placeholder || (element.kind === 'fileUpload' ? 'Drop files or browse' : 'Respondent answer')}</span>
}

function FieldProperties({ element, all, rules, readOnly, onChange, onDelete, onMove, onRulesChange }: { element: FormElement; all: FormElement[]; rules: FormRule[]; readOnly: boolean; onChange: (patch: Partial<FormElement>) => void; onDelete: () => void; onMove: (direction: -1 | 1) => void; onRulesChange: (rules: FormRule[]) => void }) {
  const isInput = inputKinds.has(element.kind)
  const sources = all.filter(item => inputKinds.has(item.kind) && item.elementKey !== element.elementKey && item.kind !== 'fileUpload')
  const addRule = () => {
    const source = sources[0]; if (!source) return
    onRulesChange([...rules, { ruleId: `rule_${element.elementKey}_${rules.length + 1}`, targetElementKey: element.elementKey, effect: 'Show', combinator: 'And', conditions: [{ sourceElementKey: source.elementKey, operator: 'Equals', value: '' }] }])
  }
  return <div className="form-properties-body">
    {element.kind !== 'pageBreak' && <label className="field"><span>{element.kind === 'instructions' ? 'Instructions' : 'Label'}</span>{element.kind === 'instructions' ? <textarea value={element.content || ''} disabled={readOnly} onChange={event => onChange({ content: event.target.value })} /> : <input value={element.label} disabled={readOnly} onChange={event => onChange({ label: event.target.value })} maxLength={300} />}</label>}
    {isInput && <><label className="field"><span>Stable field key</span><input value={element.elementKey} disabled /><small>Used by mappings and rules.</small></label><label className="field"><span>Placeholder <small>Optional</small></span><input value={element.placeholder || ''} disabled={readOnly} onChange={event => onChange({ placeholder: event.target.value })} /></label><label className="field"><span>Help text <small>Optional</small></span><textarea value={element.helpText || ''} disabled={readOnly} onChange={event => onChange({ helpText: event.target.value })} /></label><label className="switch-row"><input type="checkbox" checked={Boolean(element.required)} disabled={readOnly} onChange={event => onChange({ required: event.target.checked })} /><span><strong>Required field</strong><small>Respondents must provide a value when applicable.</small></span></label></>}
    {element.options && <OptionsEditor options={element.options} readOnly={readOnly} onChange={options => onChange({ options })} />}
    {['shortText', 'longText', 'email', 'phone'].includes(element.kind) && <div className="form-property-group"><h3>Validation</h3><label className="field"><span>Maximum length <small>Optional</small></span><input type="number" min="1" max="10000" value={element.validation?.maximumLength ?? ''} disabled={readOnly} onChange={event => onChange({ validation: { ...element.validation, maximumLength: event.target.value ? Number(event.target.value) : undefined } })} /></label>{element.kind === 'phone' && <label className="field"><span>Allowed format <small>Optional pattern</small></span><input value={element.validation?.pattern || ''} disabled={readOnly} onChange={event => onChange({ validation: { ...element.validation, pattern: event.target.value || undefined } })} placeholder="For example: ^[0-9+() -]+$" /></label>}</div>}
    {['number', 'currency'].includes(element.kind) && <div className="form-property-group"><h3>Validation</h3><div className="form-property-pair"><label className="field"><span>Minimum <small>Optional</small></span><input type="number" value={element.validation?.minimum ?? ''} disabled={readOnly} onChange={event => onChange({ validation: { ...element.validation, minimum: event.target.value ? Number(event.target.value) : undefined } })} /></label><label className="field"><span>Maximum <small>Optional</small></span><input type="number" value={element.validation?.maximum ?? ''} disabled={readOnly} onChange={event => onChange({ validation: { ...element.validation, maximum: event.target.value ? Number(event.target.value) : undefined } })} /></label></div></div>}
    {element.kind === 'fileUpload' && <div className="form-property-group"><h3>Upload limits</h3><label className="field"><span>Maximum files</span><input type="number" min="1" max="50" value={element.upload?.maximumFiles || 1} disabled={readOnly} onChange={event => onChange({ upload: { ...(element.upload || uploadDefaults(1)), maximumFiles: Number(event.target.value) } })} /></label></div>}
    {isInput && <div className="form-property-group"><div className="form-property-heading"><h3>Rules</h3><button className="button button--small" onClick={addRule} disabled={readOnly || !sources.length}><Plus size={12} />Rule</button></div>{rules.length ? rules.map((rule, index) => <RuleEditor key={rule.ruleId} rule={rule} sources={sources} readOnly={readOnly} onChange={next => onRulesChange(rules.map((item, itemIndex) => itemIndex === index ? next : item))} onDelete={() => onRulesChange(rules.filter((_, itemIndex) => itemIndex !== index))} />) : <p className="form-property-note">No conditional behavior. Add a rule to show, hide, enable, disable, require, or make this field optional.</p>}</div>}
    <div className="form-property-actions"><button className="button" onClick={() => onMove(-1)} disabled={readOnly}><ChevronUp size={13} />Move up</button><button className="button" onClick={() => onMove(1)} disabled={readOnly}><ChevronDown size={13} />Move down</button><button className="button" onClick={onDelete} disabled={readOnly}><Trash2 size={13} />Remove</button></div>
  </div>
}

function OptionsEditor({ options, readOnly, onChange }: { options: FormElement['options']; readOnly: boolean; onChange: (options: NonNullable<FormElement['options']>) => void }) {
  const values = options || []
  return <div className="form-property-group"><div className="form-property-heading"><h3>Choices</h3><button className="button button--small" disabled={readOnly} onClick={() => onChange([...values, { value: `option${values.length + 1}`, label: `Option ${values.length + 1}` }])}><Plus size={12} />Choice</button></div>{values.map((option, index) => <div className="form-option-row" key={`${option.value}-${index}`}><input aria-label={`Choice ${index + 1}`} value={option.label} disabled={readOnly} onChange={event => onChange(values.map((item, itemIndex) => itemIndex === index ? { value: keyFrom(event.target.value) || `option${index + 1}`, label: event.target.value } : item))} /><button className="icon-button" aria-label={`Remove choice ${index + 1}`} disabled={readOnly || values.length <= 2} onClick={() => onChange(values.filter((_, itemIndex) => itemIndex !== index))}><Trash2 size={13} /></button></div>)}</div>
}

function RuleEditor({ rule, sources, readOnly, onChange, onDelete }: { rule: FormRule; sources: FormElement[]; readOnly: boolean; onChange: (rule: FormRule) => void; onDelete: () => void }) {
  const updateCondition = (index: number, patch: Partial<FormRule['conditions'][number]>) => onChange({ ...rule, conditions: rule.conditions.map((condition, itemIndex) => itemIndex === index ? { ...condition, ...patch } : condition) })
  const addCondition = () => { const source = sources[0]; if (source) onChange({ ...rule, conditions: [...rule.conditions, { sourceElementKey: source.elementKey, operator: 'Equals', value: '' }] }) }
  return <div className="form-rule-editor">
    <div><select aria-label="Rule effect" value={rule.effect} disabled={readOnly} onChange={event => onChange({ ...rule, effect: event.target.value as FormRuleEffect })}>{['Show', 'Hide', 'Enable', 'Disable', 'Required', 'Optional'].map(value => <option key={value}>{value}</option>)}</select><button className="icon-button" onClick={onDelete} disabled={readOnly} aria-label="Remove rule"><Trash2 size={13} /></button></div>
    {rule.conditions.length > 1 && <label className="form-rule-combinator"><span>Match</span><select aria-label="Rule condition match" value={rule.combinator} disabled={readOnly} onChange={event => onChange({ ...rule, combinator: event.target.value as 'And' | 'Or' })}><option value="And">all conditions</option><option value="Or">any condition</option></select></label>}
    {rule.conditions.map((condition, index) => <div className="form-rule-condition" key={`${rule.ruleId}-${index}`}>
      <select aria-label={`Condition ${index + 1} source field`} value={condition.sourceElementKey} disabled={readOnly} onChange={event => updateCondition(index, { sourceElementKey: event.target.value })}>{sources.map(source => <option value={source.elementKey} key={source.elementKey}>{source.label}</option>)}</select>
      <select aria-label={`Condition ${index + 1} operator`} value={condition.operator} disabled={readOnly} onChange={event => updateCondition(index, { operator: event.target.value as FormRuleOperator })}>{['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty', 'Contains'].map(value => <option key={value}>{value}</option>)}</select>
      {!['IsEmpty', 'IsNotEmpty'].includes(condition.operator) && <input aria-label={`Condition ${index + 1} comparison value`} value={String(condition.value ?? '')} disabled={readOnly} onChange={event => updateCondition(index, { value: event.target.value })} placeholder="Value" />}
      {rule.conditions.length > 1 && <button className="icon-button" onClick={() => onChange({ ...rule, conditions: rule.conditions.filter((_, itemIndex) => itemIndex !== index) })} disabled={readOnly} aria-label={`Remove condition ${index + 1}`}><Trash2 size={12} /></button>}
    </div>)}
    <button className="button button--small form-rule-add-condition" onClick={addCondition} disabled={readOnly || !sources.length}><Plus size={12} />Condition</button>
  </div>
}

function moveAt(definition: CanonicalFormDefinition, pageIndex: number, elementIndex: number, direction: -1 | 1, commit: (next: CanonicalFormDefinition) => void) { const target = elementIndex + direction; const page = definition.pages[pageIndex]; if (!page || target < 0 || target >= page.elements.length) return; const elements = [...page.elements]; [elements[elementIndex], elements[target]] = [elements[target], elements[elementIndex]]; commit({ ...definition, pages: definition.pages.map((item, index) => index === pageIndex ? { ...item, elements } : item) }) }
function rovingKey(event:React.KeyboardEvent<HTMLElement>,selector:string){if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;const items=[...(event.currentTarget.parentElement?.querySelectorAll<HTMLElement>(selector)||[])].filter(item=>!item.hasAttribute('disabled'));const index=items.indexOf(event.currentTarget);if(index<0||!items.length)return;event.preventDefault();const next=event.key==='Home'?items[0]:event.key==='End'?items[items.length-1]:items[(index+(event.key==='ArrowRight'?1:-1)+items.length)%items.length];next.focus();next.click()}
function defaultOptions() { return [{ value: 'option1', label: 'Option 1' }, { value: 'option2', label: 'Option 2' }] }
function uploadDefaults(maximumFiles: number) { return { maximumFiles, maximumBytesPerFile: 25 * 1024 * 1024, allowedMediaTypes: ['application/pdf', 'image/jpeg', 'image/png'] } }
function keyBase(kind: FormElementKind) { return kind === 'pageBreak' ? 'pageBreak' : kind }
function keyFrom(value: string) { const words = value.trim().replace(/[^A-Za-z0-9]+/g, ' ').split(' ').filter(Boolean); return words.map((word, index) => index ? word[0].toUpperCase() + word.slice(1) : word[0]?.toLowerCase() + word.slice(1)).join('').replace(/^[^A-Za-z]+/, '') }
function uniqueKey(base: string, definition: CanonicalFormDefinition) { const root = keyFrom(base) || 'field'; const used = new Set([...definition.pages.map(page => page.pageKey), ...allElements(definition).map(element => element.elementKey)].map(value => value.toLocaleLowerCase())); let key = root; let index = 2; while (used.has(key.toLocaleLowerCase())) key = `${root}${index++}`; return key }
