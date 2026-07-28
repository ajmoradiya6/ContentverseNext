import { Boxes } from 'lucide-react'

export function Brand({ compact = false }: { compact?: boolean }) {
  return (
    <div className={`brand${compact ? ' brand--compact' : ''}`}>
      <span className="brand__mark" aria-hidden="true"><Boxes size={20} strokeWidth={2.2} /></span>
      {!compact && (
        <span className="brand__text">
          <strong>Contentverse Next</strong>
          <small>Document Management Platform</small>
        </span>
      )}
    </div>
  )
}
