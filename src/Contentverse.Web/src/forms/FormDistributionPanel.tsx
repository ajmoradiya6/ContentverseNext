import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, Check, Code2, Copy, Download, ExternalLink, Globe2, Link2, QrCode, RefreshCw, ShieldCheck } from 'lucide-react'
import { useEffect, useState } from 'react'
import { useWorkspace } from '../workspace/workspace-context'

interface Distribution { publicationId:string;status:'Active'|'Paused'|'Expired'|'Revoked';accessMode:'Public'|'VerifiedEmail'|'InvitationOnly';slug:string;availableUntil?:string;rowVersion:number;linkAvailable:boolean;publicPath?:string;embedOrigins:string[];customHostId?:string }
interface CustomHost { customHostId:string;hostname:string;status:'PendingDns'|'CertificatePending'|'Active'|'Degraded'|'Disabled';verificationName:string;verificationValue:string;dnsVerifiedAt?:string;certificateStatus:'Pending'|'Ready'|'Expiring'|'Failed';certificateExpiresAt?:string;lastHealthCheckedAt?:string;lastHealthErrorCode?:string;rowVersion:number }
interface CustomHostsResponse { hosts:CustomHost[];cnameTarget?:string }

export function FormDistributionPanel({formId,published,canPublish}:{formId:string;published:boolean;canPublish:boolean}) {
  const workspace=useWorkspace();const queryClient=useQueryClient();const [copied,setCopied]=useState(false);const [embedCopied,setEmbedCopied]=useState(false);const [origins,setOrigins]=useState('')
  const distribution=useQuery({queryKey:['form-distribution',formId],queryFn:({signal})=>workspace.api.get<Distribution>(`/api/forms/${formId}/distribution`,signal),enabled:published,retry:false})
  useEffect(()=>setOrigins((distribution.data?.embedOrigins||[]).join('\n')),[distribution.data?.rowVersion])
  const rotate=useMutation({mutationFn:()=>workspace.api.postJson<Distribution>(`/api/forms/${formId}/distribution/rotate`,{rowVersion:distribution.data?.rowVersion}),onSuccess:value=>queryClient.setQueryData(['form-distribution',formId],value)})
  const saveEmbed=useMutation({mutationFn:()=>workspace.api.putJson<Distribution>(`/api/forms/${formId}/distribution/embed-origins`,{origins:origins.split(/\r?\n|,/).map(item=>item.trim()).filter(Boolean),rowVersion:distribution.data?.rowVersion}),onSuccess:value=>queryClient.setQueryData(['form-distribution',formId],value)})
  if(!published)return <section className="form-distribution-panel"><div className="form-config-intro"><Link2 size={20}/><div><h2>Share with customers</h2><p>Publish the form before copying a customer link, downloading its QR code, or enabling embed.</p></div></div></section>
  if(distribution.isLoading)return <section className="form-distribution-panel"><div className="admin-loading">Loading publication link…</div></section>
  if(distribution.error||!distribution.data)return <section className="form-distribution-panel"><div className="inline-error">The publication link could not be loaded. Refresh the form and try again.</div></section>
  const value=distribution.data
  if(value.accessMode==='InvitationOnly')return <section className="form-distribution-panel"><div className="form-config-intro"><Link2 size={20}/><div><h2>Share with customers</h2><p>This form is invitation only. Create recipient-specific links in the Invitations section below; general links and embeds remain disabled.</p></div></div></section>
  const url=value.publicPath?`${window.location.origin}${value.publicPath}`:'';const key=value.publicPath?.slice('/f/'.length)||''
  const embedSource=key?workspace.api.absoluteUrl(`/api/public/forms/${encodeURIComponent(key)}/embed?formOrigin=${encodeURIComponent(window.location.origin)}`):''
  const snippet=embedSource?`<iframe src="${attribute(embedSource)}" title="Secure document intake" width="100%" height="800" style="border:0" loading="lazy"></iframe>`:''
  async function copy(){if(!url)return;await navigator.clipboard.writeText(url);setCopied(true);window.setTimeout(()=>setCopied(false),1800)}
  async function copyEmbed(){if(!snippet)return;await navigator.clipboard.writeText(snippet);setEmbedCopied(true);window.setTimeout(()=>setEmbedCopied(false),1800)}
  async function downloadQr(){const blob=await workspace.api.download(`/api/forms/${formId}/distribution/qr?origin=${encodeURIComponent(window.location.origin)}`);const href=URL.createObjectURL(blob);const anchor=document.createElement('a');anchor.href=href;anchor.download=`form-${formId}-qr.svg`;anchor.click();URL.revokeObjectURL(href)}
  return <section className="form-distribution-panel"><div className="form-config-intro"><QrCode size={20}/><div><h2>Share with customers</h2><p>Use one stable hosted link in email, websites, printed material, or an allowlisted embed.</p></div></div>
    {!value.linkAvailable?<div className="form-distribution-legacy"><strong>This publication predates reusable link storage.</strong><span>Replace its link once to enable copy, open, QR, and embed actions. The previous link will stop working.</span><button className="button button--primary" disabled={!canPublish||rotate.isPending} onClick={()=>rotate.mutate()}><RefreshCw size={15}/>{rotate.isPending?'Creating…':'Create reusable link'}</button></div>:<div className="form-distribution-content"><label className="field"><span>Customer link</span><span className="form-distribution-url"><input readOnly value={url}/><button className="button" onClick={()=>void copy()}>{copied?<Check size={15}/>:<Copy size={15}/>} {copied?'Copied':'Copy'}</button></span></label><div className="form-distribution-actions"><button className="button" onClick={()=>window.open(url,'_blank','noopener,noreferrer')}><ExternalLink size={15}/>Open form</button><button className="button" onClick={()=>void downloadQr()}><Download size={15}/>Download QR</button><button className="button button--link" disabled={!canPublish||rotate.isPending} onClick={()=>{if(window.confirm('Replace this public link? The current link, QR code, and embed snippet will stop working immediately.'))rotate.mutate()}}><RefreshCw size={15}/>{rotate.isPending?'Replacing…':'Replace link'}</button></div><div className="form-distribution-facts"><span><small>Access</small><strong>{value.accessMode==='VerifiedEmail'?'Verified email':'Public link'}</strong></span><span><small>Status</small><strong>{value.status}</strong></span>{value.availableUntil&&<span><small>Available until</small><strong>{new Date(value.availableUntil).toLocaleString()}</strong></span>}</div>
      <div className="form-embed-settings"><div className="form-embed-heading"><ShieldCheck size={18}/><span><strong>Secure website embed</strong><small>Only exact approved website origins can frame this form.</small></span></div><label className="field"><span>Allowed origins <small>One per line, maximum 20</small></span><textarea rows={3} value={origins} disabled={!canPublish} onChange={event=>setOrigins(event.target.value)} placeholder={'https://portal.customer.com\nhttps://www.customer.com'}/><small>HTTPS origins only. Wildcards, paths, query strings, and credentials are rejected. HTTP is allowed only for localhost development.</small></label><button className="button" disabled={!canPublish||saveEmbed.isPending} onClick={()=>saveEmbed.mutate()}><ShieldCheck size={15}/>{saveEmbed.isPending?'Saving…':'Save allowed origins'}</button>
        {value.embedOrigins.length>0&&snippet&&<label className="field form-embed-snippet"><span>Iframe snippet</span><textarea readOnly rows={4} value={snippet}/><button className="button" onClick={()=>void copyEmbed()}>{embedCopied?<Check size={15}/>:<Code2 size={15}/>} {embedCopied?'Copied':'Copy embed code'}</button></label>}</div></div>}
    {value.linkAvailable&&<CustomDomainSettings formId={formId} distribution={value} canPublish={canPublish}/>}
    {(rotate.error||saveEmbed.error)&&<div className="inline-error">{(rotate.error||saveEmbed.error)?.message}</div>}
  </section>
}

function attribute(value:string){return value.replaceAll('&','&amp;').replaceAll('"','&quot;')}

function CustomDomainSettings({formId,distribution,canPublish}:{formId:string;distribution:Distribution;canPublish:boolean}) {
  const workspace=useWorkspace();const queryClient=useQueryClient();const [hostname,setHostname]=useState('');const [selected,setSelected]=useState(distribution.customHostId||'')
  const domains=useQuery({queryKey:['form-custom-hosts'],queryFn:({signal})=>workspace.api.get<CustomHostsResponse>('/api/forms/custom-hosts',signal),refetchInterval:30_000})
  useEffect(()=>setSelected(distribution.customHostId||''),[distribution.customHostId])
  const refresh=()=>queryClient.invalidateQueries({queryKey:['form-custom-hosts']})
  const create=useMutation({mutationFn:()=>workspace.api.postJson<CustomHost>('/api/forms/custom-hosts',{hostname,contentverseOrigin:window.location.origin}),onSuccess:async()=>{setHostname('');await refresh()}})
  const verify=useMutation({mutationFn:(host:CustomHost)=>workspace.api.postJson<CustomHost>('/api/forms/custom-hosts/'+host.customHostId+'/verify',{rowVersion:host.rowVersion}),onSuccess:refresh})
  const assign=useMutation({mutationFn:()=>workspace.api.putJson<Distribution>('/api/forms/'+formId+'/distribution/custom-host',{customHostId:selected||null,rowVersion:distribution.rowVersion}),onSuccess:value=>queryClient.setQueryData(['form-distribution',formId],value)})
  const disable=useMutation({mutationFn:(host:CustomHost)=>workspace.api.postJson<CustomHost>('/api/forms/custom-hosts/'+host.customHostId+'/disable',{rowVersion:host.rowVersion}),onSuccess:async()=>{await Promise.all([refresh(),queryClient.invalidateQueries({queryKey:['form-distribution',formId]})])}})
  const hosts=domains.data?.hosts||[];const assignable=hosts.filter(host=>host.status!=='PendingDns'&&host.status!=='Disabled')
  const current=hosts.find(host=>host.customHostId===distribution.customHostId)
  const error=create.error||verify.error||assign.error||disable.error
  return <div className="form-custom-domain-settings">
    <div className="form-embed-heading"><Globe2 size={18}/><span><strong>Customer domain</strong><small>Reuse a verified domain and keep the hosted Contentverse link as the fallback.</small></span></div>
    <div className="form-custom-domain-create"><label className="field"><span>Add a domain</span><input value={hostname} disabled={!canPublish} onChange={event=>setHostname(event.target.value)} placeholder="forms.customer.com" onKeyDown={event=>{if(event.key==='Enter'&&hostname.trim()){event.preventDefault();create.mutate()}}}/></label><button className="button" disabled={!canPublish||!hostname.trim()||create.isPending} onClick={()=>create.mutate()}>{create.isPending?'Adding…':'Add domain'}</button></div>
    {domains.data&&!domains.data.cnameTarget&&<div className="form-domain-note">An administrator must configure <code>Forms:CustomDomains:CnameTarget</code> before customer DNS can be completed.</div>}
    {hosts.map(host=><div className="form-domain-card" key={host.customHostId}>
      <div className="form-domain-card__heading"><span><strong>{host.hostname}</strong><small>{domainStatus(host)}</small></span><span className={'form-domain-status form-domain-status--'+host.status.toLowerCase()}>{host.status.replace(/([a-z])([A-Z])/g,'$1 $2')}</span></div>
      {host.status==='PendingDns'&&<div className="form-domain-dns"><p>Add these records at the domain's DNS provider, then verify ownership.</p><DnsRecord type="TXT" name={host.verificationName} value={host.verificationValue}/>{domains.data?.cnameTarget&&<DnsRecord type="CNAME" name={host.hostname} value={domains.data.cnameTarget}/>}<button className="button" disabled={!canPublish||verify.isPending} onClick={()=>verify.mutate(host)}><ShieldCheck size={15}/>{verify.isPending?'Checking DNS…':'Verify DNS'}</button></div>}
      {host.status!=='PendingDns'&&host.status!=='Disabled'&&<div className="form-domain-health"><span>Certificate: <strong>{host.certificateStatus}</strong>{host.certificateExpiresAt&&' · expires '+new Date(host.certificateExpiresAt).toLocaleDateString()}</span>{host.lastHealthErrorCode&&<small>Last check: {host.lastHealthErrorCode}</small>}</div>}
      {host.status!=='Disabled'&&<button className="button button--link" disabled={!canPublish||disable.isPending} onClick={()=>{if(window.confirm('Disable '+host.hostname+'? Any assigned forms will immediately fall back to their Contentverse hosted links.'))disable.mutate(host)}}><Ban size={14}/>Disable</button>}
    </div>)}
    {assignable.length>0&&<div className="form-domain-assignment"><label className="field"><span>Domain for this form</span><select disabled={!canPublish} value={selected} onChange={event=>setSelected(event.target.value)}><option value="">Contentverse hosted link only</option>{assignable.map(host=><option key={host.customHostId} value={host.customHostId}>{host.hostname} · {host.status}</option>)}</select></label><button className="button" disabled={!canPublish||assign.isPending||selected===(distribution.customHostId||'')} onClick={()=>assign.mutate()}>{assign.isPending?'Saving…':'Save domain'}</button></div>}
    {current?.status==='Active'&&<label className="field"><span>Customer-domain link</span><span className="form-distribution-url"><input readOnly value={'https://'+current.hostname+'/'+distribution.slug}/><button className="button" onClick={()=>void navigator.clipboard.writeText('https://'+current.hostname+'/'+distribution.slug)}><Copy size={15}/>Copy</button></span></label>}
    {error&&<div className="inline-error">{error.message}</div>}
  </div>
}

function DnsRecord({type,name,value}:{type:string;name:string;value:string}) {
  return <div className="form-domain-record"><span>{type}</span><code>{name}</code><code>{value}</code><button className="icon-button" aria-label={'Copy '+type+' record'} onClick={()=>void navigator.clipboard.writeText(value)}><Copy size={14}/></button></div>
}

function domainStatus(host:CustomHost) {
  if(host.status==='PendingDns')return 'Waiting for DNS ownership verification'
  if(host.status==='CertificatePending')return 'DNS verified; waiting for the platform certificate'
  if(host.status==='Active')return 'HTTPS is healthy and this domain can serve assigned forms'
  if(host.status==='Degraded')return 'HTTPS health failed repeatedly; hosted links remain available'
  return 'Disabled; no forms are routed through this domain'
}
