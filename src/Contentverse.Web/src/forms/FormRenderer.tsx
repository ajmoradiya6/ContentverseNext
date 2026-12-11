import type { CanonicalFormDefinition, FormElement, FormRule } from './models'
import { useEffect, useRef, useState } from 'react'

export function FormRenderer({ definition, values = {}, onChange, onFiles, preview = false }: {
  definition: CanonicalFormDefinition
  values?: Record<string, unknown>
  onChange?: (key: string, value: unknown) => void
  onFiles?: (key: string, files: FileList) => void
  preview?: boolean
}) {
  const state = evaluateRules(definition, values)
  if (!definition.pages.length) return <div className="public-form-empty"><strong>This form has no fields yet</strong><span>Add fields from the palette to preview the customer experience.</span></div>
  return <div className={`public-form-renderer${preview ? ' is-preview' : ''}`}>
    <header><h2>{definition.title}</h2></header>
    {definition.pages.map((page, pageIndex) => <section className="public-form-page" key={page.pageKey}>
      {definition.pages.length > 1 && <small>Step {pageIndex + 1} of {definition.pages.length}</small>}
      <h3>{page.title}</h3>{page.description && <p>{page.description}</p>}
      <div className="public-form-fields">{page.elements.map(element => state[element.elementKey]?.hidden ? null :
        <RenderedElement key={element.elementKey} element={element} value={values[element.elementKey]}
          disabled={state[element.elementKey]?.disabled} required={state[element.elementKey]?.required ?? element.required}
          onChange={value => onChange?.(element.elementKey, value)} onFiles={onFiles} />)}</div>
    </section>)}
  </div>
}

function RenderedElement({ element, value, disabled, required, onChange, onFiles }: { element: FormElement; value: unknown; disabled?: boolean; required?: boolean; onChange: (value: unknown) => void; onFiles?: (key: string, files: FileList) => void }) {
  if (element.kind === 'heading') return <h3 className="form-render-heading">{element.label}</h3>
  if (element.kind === 'section') return <h4 className="form-render-section">{element.label}</h4>
  if (element.kind === 'instructions') return <p className="form-render-instructions">{element.content || element.label}</p>
  if (element.kind === 'pageBreak') return <hr className="form-render-break" />
  const inputId='form-field-'+element.elementKey;const labelId=inputId+'-label';const helpId=element.helpText?inputId+'-help':undefined
  const label=<>{element.label}{required&&<b aria-hidden="true"> *</b>}</>
  const help=element.helpText&&<small id={helpId}>{element.helpText}</small>
  if(element.kind==='radioGroup'||element.kind==='checkboxGroup'||element.kind==='yesNo'){
    const options=element.kind==='yesNo'?[{value:'true',label:'Yes'},{value:'false',label:'No'}]:element.options||[]
    return <fieldset className={'field public-form-field public-form-field--'+element.kind} disabled={disabled} aria-required={required} aria-describedby={helpId}>
      <legend>{label}</legend><span className="form-render-choices">{options.map(option=>{const checked=element.kind==='checkboxGroup'?Array.isArray(value)&&value.includes(option.value):element.kind==='yesNo'?value===(option.value==='true'):value===option.value;return <label key={option.value}><input checked={checked} type={element.kind==='checkboxGroup'?'checkbox':'radio'} name={element.elementKey} value={option.value} onChange={event=>onChange(element.kind==='checkboxGroup'?toggleChoice(value,option.value,event.target.checked):element.kind==='yesNo'?option.value==='true':option.value)}/>{option.label}</label>})}</span>{help}
    </fieldset>
  }
  if(element.kind==='consent')return <fieldset className="field public-form-field public-form-field--consent" disabled={disabled} aria-required={required} aria-describedby={helpId}><legend>{label}</legend><label className="form-render-consent"><input type="checkbox" checked={Boolean(value)} required={required} onChange={event=>onChange(event.target.checked)}/>I agree</label>{help}</fieldset>
  if(element.kind==='signature'||element.kind==='initials')return <div className={'field public-form-field public-form-field--'+element.kind} role="group" aria-labelledby={labelId} aria-describedby={helpId} aria-required={required}><span id={labelId}>{label}</span><SignatureField value={value} initials={element.kind==='initials'} disabled={disabled} onChange={onChange}/>{help}</div>
  const common={id:inputId,disabled,required,'aria-describedby':helpId}
  return <div className={'field public-form-field public-form-field--'+element.kind}><label htmlFor={inputId}>{label}</label>
    {element.kind==='longText'?<textarea {...common} value={String(value??'')} placeholder={element.placeholder} onChange={event=>onChange(event.target.value)}/>
      :element.kind==='dropdown'?<select {...common} value={String(value??'')} onChange={event=>onChange(event.target.value)}><option value="">Select an option</option>{element.options?.map(option=><option key={option.value} value={option.value}>{option.label}</option>)}</select>
      :element.kind==='fileUpload'?<span className="form-render-upload"><input {...common} type="file" multiple={(element.upload?.maximumFiles||1)>1} onChange={event=>event.target.files&&onFiles?.(element.elementKey,event.target.files)}/><small>Up to {element.upload?.maximumFiles||1} file{(element.upload?.maximumFiles||1)>1?'s':''}</small></span>
      :<input {...common} type={inputType(element.kind)} autoComplete={autoComplete(element.kind)} value={String(value??'')} placeholder={element.placeholder} min={element.validation?.minimum} max={element.validation?.maximum} minLength={element.validation?.minimumLength} maxLength={element.validation?.maximumLength} pattern={element.validation?.pattern} onChange={event=>onChange(event.target.value)}/>}
    {help}</div>
}

type SignaturePoint = { x: number; y: number }
type SignatureValue = { mode: 'drawn'; strokes: SignaturePoint[][]; signedAt: string } | { mode: 'typed'; value: string; signedAt: string }

function SignatureField({ value, initials, disabled, onChange }: { value: unknown; initials: boolean; disabled?: boolean; onChange: (value: unknown) => void }) {
  const existing = value && typeof value === 'object' ? value as SignatureValue : undefined
  const [mode, setMode] = useState<'drawn' | 'typed'>(existing?.mode || 'drawn')
  const [strokes, setStrokes] = useState<SignaturePoint[][]>(existing?.mode === 'drawn' ? existing.strokes : [])
  const [typed, setTyped] = useState(existing?.mode === 'typed' ? existing.value : '')
  const active = useRef<SignaturePoint[] | undefined>(undefined)
  const canvas = useRef<HTMLCanvasElement>(null)
  useEffect(() => {
    const target = canvas.current; if (!target) return
    const context = target.getContext('2d'); if (!context) return
    const ratio = window.devicePixelRatio || 1; const rect = target.getBoundingClientRect()
    target.width = Math.max(1, Math.round(rect.width * ratio)); target.height = Math.max(1, Math.round(rect.height * ratio))
    context.scale(ratio, ratio); context.clearRect(0, 0, rect.width, rect.height); context.lineWidth = 2; context.lineCap = 'round'; context.strokeStyle = '#17171c'
    strokes.forEach(stroke => { context.beginPath(); stroke.forEach((point, index) => index ? context.lineTo(point.x * rect.width, point.y * rect.height) : context.moveTo(point.x * rect.width, point.y * rect.height)); context.stroke() })
  }, [strokes, mode])
  const point = (event: React.PointerEvent<HTMLCanvasElement>) => { const rect = event.currentTarget.getBoundingClientRect(); return { x: Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width)), y: Math.max(0, Math.min(1, (event.clientY - rect.top) / rect.height)) } }
  const finish = (event: React.PointerEvent<HTMLCanvasElement>) => {
    if (!active.current) return; const stroke = active.current; active.current = undefined; event.currentTarget.releasePointerCapture(event.pointerId)
    if (stroke.length < 2) return
    const completed = [...strokes, stroke]; setStrokes(completed); onChange({ mode: 'drawn', strokes: completed, signedAt: new Date().toISOString() } satisfies SignatureValue)
  }
  const move = (event: React.PointerEvent<HTMLCanvasElement>) => {
    if (!active.current) return; const previous = active.current[active.current.length - 1]; const next = point(event); active.current.push(next)
    const context = event.currentTarget.getContext('2d'); const rect = event.currentTarget.getBoundingClientRect(); if (!context) return
    context.beginPath(); context.moveTo(previous.x * rect.width, previous.y * rect.height); context.lineTo(next.x * rect.width, next.y * rect.height); context.stroke()
  }
  const clear = () => { setStrokes([]); setTyped(''); onChange(null) }
  return <span className="form-signature-capture">
    <span className="form-signature-modes" role="group" aria-label={initials?'Initials input method':'Signature input method'}><button type="button" aria-pressed={mode==='drawn'} className={mode === 'drawn' ? 'is-active' : ''} disabled={disabled} onClick={() => { setMode('drawn'); clear() }}>Draw</button><button type="button" aria-pressed={mode==='typed'} className={mode === 'typed' ? 'is-active' : ''} disabled={disabled} onClick={() => { setMode('typed'); clear() }}>Type</button></span>
    {mode === 'drawn' ? <canvas ref={canvas} role="img" aria-label={initials ? 'Drawn initials area. Choose Type for keyboard input.' : 'Drawn signature area. Choose Type for keyboard input.'} onPointerDown={event => { if (disabled) return; active.current = [point(event)]; event.currentTarget.setPointerCapture(event.pointerId) }} onPointerMove={move} onPointerUp={finish} onPointerCancel={finish} />
      : <input disabled={disabled} maxLength={120} value={typed} placeholder={initials ? 'Type initials' : 'Type full name'} onChange={event => { const next = event.target.value; setTyped(next); onChange(next ? { mode: 'typed', value: next, signedAt: new Date().toISOString() } satisfies SignatureValue : null) }} />}
    <span><small>{mode === 'drawn' ? 'Use a mouse, pen, or finger.' : 'Typing your name represents your electronic signature.'}</small><button type="button" disabled={disabled || (!strokes.length && !typed)} onClick={clear}>Clear</button></span>
  </span>
}

function inputType(kind: FormElement['kind']) { return kind === 'number' || kind === 'currency' ? 'number' : kind === 'date' ? 'date' : kind === 'dateTime' ? 'datetime-local' : kind === 'email' ? 'email' : kind === 'phone' ? 'tel' : 'text' }
function autoComplete(kind:FormElement['kind']){return kind==='email'?'email':kind==='phone'?'tel':undefined}

function toggleChoice(value: unknown, option: string, checked: boolean) {
  const current = Array.isArray(value) ? value.filter(item => typeof item === 'string') as string[] : []
  return checked ? [...new Set([...current, option])] : current.filter(item => item !== option)
}

function evaluateRules(definition: CanonicalFormDefinition, values: Record<string, unknown>) {
  const state: Record<string, { hidden?: boolean; disabled?: boolean; required?: boolean }> = {}
  definition.rules.forEach(rule => {
    const matches = rule.conditions.map(condition => matchCondition(values[condition.sourceElementKey], condition.operator, condition.value))
    const applies = rule.combinator === 'And' ? matches.every(Boolean) : matches.some(Boolean)
    const target = state[rule.targetElementKey] ||= {}
    applyEffect(target, rule, applies)
  })
  return state
}

function matchCondition(actual: unknown, operator: string, expected: unknown) {
  const empty = actual === undefined || actual === null || actual === '' || (Array.isArray(actual) && !actual.length)
  if (operator === 'IsEmpty') return empty
  if (operator === 'IsNotEmpty') return !empty
  if (operator === 'NotEquals') return String(actual ?? '') !== String(expected ?? '')
  if (operator === 'Contains') return String(actual ?? '').includes(String(expected ?? ''))
  return String(actual ?? '') === String(expected ?? '')
}

function applyEffect(target: { hidden?: boolean; disabled?: boolean; required?: boolean }, rule: FormRule, applies: boolean) {
  if (rule.effect === 'Show') target.hidden = !applies
  if (rule.effect === 'Hide') target.hidden = applies
  if (rule.effect === 'Enable') target.disabled = !applies
  if (rule.effect === 'Disable') target.disabled = applies
  if (rule.effect === 'Required') target.required = applies
  if (rule.effect === 'Optional') target.required = !applies
}
