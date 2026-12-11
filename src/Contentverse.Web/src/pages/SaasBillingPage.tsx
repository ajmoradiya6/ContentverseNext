import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  CalendarDays, Check, Copy, CreditCard, Download, ExternalLink, FileText,
  LoaderCircle, Minus, Plus, ReceiptText, RefreshCw, ShieldCheck, UsersRound,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { ReactNode } from 'react'
import type {
  BillingCheckoutSession, BillingInvoiceSummary, BillingPortalSession,
  BillingSeatChangePreview, BillingSeatChangeResult, SaasBillingOverview,
} from '../types'
import { AppShell } from '../components/AppShell'
import { useWorkspace } from '../workspace/workspace-context'

type BillingView = 'overview' | 'seats' | 'invoices'

export function SaasBillingPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [view, setView] = useState<BillingView>('overview')
  const [seats, setSeats] = useState(5)
  const [pendingSeatTarget, setPendingSeatTarget] = useState<number>()
  const checkoutResult = new URLSearchParams(window.location.search).get('checkout')
  const [confirmationDeadline] = useState(() => Date.now() + 120_000)
  const billing = useQuery({
    queryKey: ['saas-billing'],
    queryFn: ({ signal }) => workspace.api.get<SaasBillingOverview>('/admin/saas/billing/', signal),
    refetchInterval: query => {
      const data = query.state.data
      const confirmingCheckout = checkoutResult === 'success'
        && !data?.externalSubscriptionId
        && Date.now() < confirmationDeadline
      const confirmingSeats = pendingSeatTarget !== undefined
        && data?.subscription.purchasedSeats !== pendingSeatTarget
      return confirmingCheckout || confirmingSeats ? 1_500 : false
    },
  })
  const hasSubscription = Boolean(billing.data?.externalSubscriptionId)
  const invoices = useQuery({
    queryKey: ['saas-billing-invoices', billing.data?.externalSubscriptionId],
    queryFn: ({ signal }) => workspace.api.get<BillingInvoiceSummary[]>(
      '/admin/saas/billing/invoices',
      signal,
    ),
    enabled: hasSubscription,
  })
  const checkout = useMutation({
    mutationFn: (quantity: number) =>
      workspace.api.postJson<BillingCheckoutSession>('/admin/saas/billing/checkout', { seats: quantity }),
    onSuccess: session => window.location.assign(session.checkoutUrl),
  })
  const portal = useMutation({
    mutationFn: () => workspace.api.postJson<BillingPortalSession>('/admin/saas/billing/portal', {}),
    onSuccess: session => window.location.assign(session.portalUrl),
  })
  const preview = useMutation({
    mutationFn: (quantity: number) =>
      workspace.api.postJson<BillingSeatChangePreview>('/admin/saas/billing/seats/preview', { seats: quantity }),
  })
  const purchaseSeats = useMutation({
    mutationFn: (quantity: number) =>
      workspace.api.postJson<BillingSeatChangeResult>('/admin/saas/billing/seats', { seats: quantity }),
    onSuccess: result => {
      setPendingSeatTarget(result.requestedSeats)
      preview.reset()
      void queryClient.invalidateQueries({ queryKey: ['saas-billing-invoices'] })
      void billing.refetch()
    },
  })
  const purchasedSeats = billing.data?.subscription.purchasedSeats
  useEffect(() => {
    if (purchasedSeats === undefined) return
    setSeats(value => value <= purchasedSeats ? purchasedSeats + 1 : value)
    if (pendingSeatTarget === purchasedSeats) setPendingSeatTarget(undefined)
  }, [pendingSeatTarget, purchasedSeats])

  const monthlyTotal = useMemo(
    () => billing.data?.price ? billing.data.price.unitAmountMinor * seats : 0,
    [billing.data?.price, seats],
  )
  const subscriptionConfirmed = Boolean(billing.data?.externalSubscriptionId)

  return <AppShell pageTitle="Subscription & Billing" showDocumentTools={false}>
    <section className="access-page billing-page">
      <div className="page-heading access-page__heading">
        <div><h1>Subscription & Billing</h1><p>Manage your Contentverse plan, capacity, invoices, and payment details</p></div>
        <button className="button" onClick={() => void Promise.all([billing.refetch(), invoices.refetch()])} disabled={billing.isFetching}>
          <RefreshCw size={16} className={billing.isFetching ? 'spin' : ''} />Refresh
        </button>
      </div>

      {checkoutResult === 'success' && <BillingNotice confirmed={subscriptionConfirmed} />}
      {checkoutResult === 'cancelled' && <div className="billing-notice">
        <CreditCard size={17} /><span>Checkout was cancelled. No subscription changes were made.</span>
      </div>}
      {pendingSeatTarget !== undefined && <div className="billing-notice billing-notice--success">
        <LoaderCircle className="spin" size={17} /><span><strong>Payment submitted.</strong> Confirming {pendingSeatTarget} seats with Stripe...</span>
      </div>}

      {billing.isLoading ? <div className="admin-loading admin-loading--page">Loading subscription...</div>
        : billing.isError || !billing.data ? <BillingError message={billing.error?.message} />
          : <>
              {hasSubscription && <nav className="billing-tabs app-tabs" aria-label="Billing sections">
                <Tab active={view === 'overview'} onClick={() => setView('overview')} icon={ShieldCheck} label="Overview" />
                <Tab active={view === 'seats'} onClick={() => setView('seats')} icon={UsersRound} label="Manage seats" />
                <Tab active={view === 'invoices'} onClick={() => setView('invoices')} icon={ReceiptText} label="Invoices" />
              </nav>}
              {!hasSubscription
                ? <InitialPurchase
                    overview={billing.data}
                    seats={seats}
                    total={monthlyTotal}
                    pending={checkout.isPending}
                    error={checkout.error?.message}
                    onSeatsChange={setSeats}
                    onCheckout={() => checkout.mutate(seats)}
                  />
                : view === 'overview'
                  ? <BillingOverview
                      overview={billing.data}
                      openingPortal={portal.isPending}
                      portalError={portal.error?.message}
                      onOpenPortal={() => portal.mutate()}
                    />
                  : view === 'seats'
                    ? <SeatManagement
                        overview={billing.data}
                        seats={seats}
                        preview={preview.data}
                        previewPending={preview.isPending}
                        purchasePending={purchaseSeats.isPending}
                        error={preview.error?.message || purchaseSeats.error?.message}
                        onSeatsChange={value => {
                          setSeats(value)
                          preview.reset()
                        }}
                        onPreview={() => preview.mutate(seats)}
                        onConfirm={() => purchaseSeats.mutate(seats)}
                        onOpenPortal={() => portal.mutate()}
                      />
                    : <Invoices invoices={invoices.data} loading={invoices.isLoading} error={invoices.error?.message} />}
            </>}
    </section>
  </AppShell>
}

function BillingOverview({
  overview, openingPortal, portalError, onOpenPortal,
}: {
  overview: SaasBillingOverview
  openingPortal: boolean
  portalError?: string
  onOpenPortal: () => void
}) {
  const subscription = overview.subscription
  const consumed = subscription.assignedSeats + subscription.pendingSeats
  return <div className="billing-overview-grid">
    <section className="billing-plan-panel">
      <div className="billing-plan-panel__heading">
        <span><ShieldCheck size={20} /></span>
        <div><small>Current plan</small><h2>{subscription.planName}</h2></div>
        <i className={`status ${subscriptionStatusClass(subscription.status)}`}>{subscription.status}</i>
      </div>
      <div className="billing-facts billing-facts--four">
        <Fact icon={UsersRound} label="Purchased seats" value={subscription.purchasedSeats.toString()} />
        <Fact icon={UsersRound} label="Seats in use" value={`${consumed} of ${subscription.purchasedSeats}`} />
        <Fact icon={CreditCard} label="Billing" value={overview.price ? `${formatMoney(overview.price.unitAmountMinor, overview.price.currency)} / user / ${overview.price.billingInterval}` : 'Not configured'} />
        <Fact icon={CalendarDays} label="Next renewal" value={subscription.currentPeriodEndsAt ? formatDate(subscription.currentPeriodEndsAt) : 'Not scheduled'} />
      </div>
      <div className="billing-details">
        <Detail label="Subscription ID">
          <code>{overview.externalSubscriptionId}</code>
          <button className="icon-button" title="Copy subscription ID" onClick={() => void navigator.clipboard.writeText(overview.externalSubscriptionId || '')}><Copy size={14} /></button>
        </Detail>
        <Detail label="Billing status"><span>{overview.cancelAtPeriodEnd ? 'Cancels at period end' : 'Renews automatically'}</span></Detail>
        <Detail label="Available capacity"><span>{subscription.availableSeats} seats</span></Detail>
      </div>
    </section>

    <section className="billing-management-panel">
      <span className="billing-management-panel__icon"><CreditCard size={20} /></span>
      <div><small>PAYMENT & BILLING</small><h2>Billing details</h2><p>Update payment methods, company and tax information, download receipts, or manage cancellation securely in Stripe.</p></div>
      {portalError && <p className="form-error">{portalError}</p>}
      <button className="button button--primary button--full" onClick={onOpenPortal} disabled={openingPortal}>
        {openingPortal ? <LoaderCircle className="spin" size={17} /> : <ExternalLink size={17} />}
        {openingPortal ? 'Opening billing...' : 'Manage billing'}
      </button>
      <p className="billing-security"><ShieldCheck size={14} />Payment information is managed by Stripe.</p>
    </section>
  </div>
}

function SeatManagement({
  overview, seats, preview, previewPending, purchasePending, error,
  onSeatsChange, onPreview, onConfirm, onOpenPortal,
}: {
  overview: SaasBillingOverview
  seats: number
  preview?: BillingSeatChangePreview
  previewPending: boolean
  purchasePending: boolean
  error?: string
  onSeatsChange: (value: number) => void
  onPreview: () => void
  onConfirm: () => void
  onOpenPortal: () => void
}) {
  const subscription = overview.subscription
  const minimum = subscription.purchasedSeats + 1
  const added = Math.max(0, seats - subscription.purchasedSeats)
  return <div className="billing-seat-layout">
    <section className="billing-seat-panel">
      <div className="billing-section-heading"><div><h2>Add user seats</h2><p>New seats become available after Stripe confirms the prorated payment.</p></div></div>
      <div className="seat-usage">
        <span><small>Purchased</small><strong>{subscription.purchasedSeats}</strong></span>
        <span><small>Assigned</small><strong>{subscription.assignedSeats}</strong></span>
        <span><small>Pending invites</small><strong>{subscription.pendingSeats}</strong></span>
        <span><small>Available</small><strong>{subscription.availableSeats}</strong></span>
      </div>
      <label className="seat-stepper-label">New total capacity</label>
      <div className="seat-stepper">
        <button aria-label="Decrease seats" onClick={() => onSeatsChange(Math.max(minimum, seats - 1))}><Minus size={17} /></button>
        <input aria-label="New total seats" type="number" min={minimum} max="10000" value={seats} onChange={event => onSeatsChange(Math.min(10000, Math.max(minimum, Number(event.target.value) || minimum)))} />
        <button aria-label="Increase seats" onClick={() => onSeatsChange(Math.min(10000, seats + 1))}><Plus size={17} /></button>
      </div>
      <div className="billing-total">
        <span>{added} additional {added === 1 ? 'seat' : 'seats'}</span>
        <strong>{overview.price ? formatMoney(overview.price.unitAmountMinor * seats, overview.price.currency) : '-'}</strong>
        <small>New recurring total per {overview.price?.billingInterval || 'billing period'}</small>
      </div>
      {error && <p className="form-error">{error}</p>}
      <button className="button button--primary button--full" disabled={previewPending || added < 1} onClick={onPreview}>
        {previewPending ? <LoaderCircle className="spin" size={17} /> : <CreditCard size={17} />}
        {previewPending ? 'Calculating charge...' : 'Review seat purchase'}
      </button>
      <button className="billing-link-button" onClick={onOpenPortal}>Need fewer seats? Schedule a reduction in Manage billing.</button>
    </section>

    <section className="billing-preview-panel">
      <div className="billing-section-heading"><div><h2>Purchase summary</h2><p>Stripe calculates the exact charge for the remaining billing period.</p></div></div>
      {!preview
        ? <div className="billing-preview-empty"><ReceiptText size={24} /><span>Choose the new capacity and review the charge before confirming.</span></div>
        : <>
            <dl className="billing-preview-details">
              <div><dt>Current capacity</dt><dd>{preview.currentSeats} seats</dd></div>
              <div><dt>New capacity</dt><dd>{preview.requestedSeats} seats</dd></div>
              <div><dt>Added seats</dt><dd>{preview.requestedSeats - preview.currentSeats}</dd></div>
              <div className="billing-preview-details__total"><dt>Due now</dt><dd>{formatMoney(preview.amountDueMinor, preview.currency)}</dd></div>
              <div><dt>Next renewal</dt><dd>{preview.nextRenewalAt ? formatDate(preview.nextRenewalAt) : 'Current billing date'}</dd></div>
            </dl>
            <p className="billing-preview-warning">Your saved payment method will be charged. Seats activate only after Stripe confirms payment.</p>
            <button className="button button--primary button--full" onClick={onConfirm} disabled={purchasePending}>
              {purchasePending ? <LoaderCircle className="spin" size={17} /> : <Check size={17} />}
              {purchasePending ? 'Submitting purchase...' : `Confirm ${preview.requestedSeats} seats`}
            </button>
          </>}
    </section>
  </div>
}

function Invoices({ invoices, loading, error }: { invoices?: BillingInvoiceSummary[]; loading: boolean; error?: string }) {
  return <section className="billing-invoices-panel">
    <div className="billing-section-heading"><div><h2>Invoices & receipts</h2><p>View payment status and download documents issued by Stripe.</p></div></div>
    {loading ? <div className="admin-loading">Loading invoices...</div>
      : error ? <BillingError message={error} />
        : !invoices?.length ? <div className="billing-preview-empty"><FileText size={24} /><span>No invoices are available yet.</span></div>
          : <div className="billing-invoice-table">
              <div className="billing-invoice-table__head"><span>Invoice</span><span>Date</span><span>Period</span><span>Amount</span><span>Status</span><span>Actions</span></div>
              {invoices.map(invoice => <div key={invoice.invoiceId}>
                <span><strong>{invoice.invoiceNumber || invoice.invoiceId}</strong><small>{invoice.invoiceId}</small></span>
                <span>{formatDate(invoice.createdAt)}</span>
                <span>{formatShortDate(invoice.periodStartsAt)} - {formatShortDate(invoice.periodEndsAt)}</span>
                <span>{formatMoney(invoice.amountPaidMinor || invoice.amountDueMinor, invoice.currency)}</span>
                <span><i className={`status ${invoice.status === 'paid' ? 'status--success' : 'status--warning'}`}>{invoice.status}</i></span>
                <span className="billing-invoice-actions">
                  {invoice.hostedInvoiceUrl && <a className="icon-button" title="View invoice" href={invoice.hostedInvoiceUrl} target="_blank" rel="noreferrer"><ExternalLink size={14} /></a>}
                  {invoice.invoicePdfUrl && <a className="icon-button" title="Download PDF" href={invoice.invoicePdfUrl} target="_blank" rel="noreferrer"><Download size={14} /></a>}
                </span>
              </div>)}
            </div>}
  </section>
}

function InitialPurchase({
  overview, seats, total, pending, error, onSeatsChange, onCheckout,
}: {
  overview: SaasBillingOverview
  seats: number
  total: number
  pending: boolean
  error?: string
  onSeatsChange: (value: number) => void
  onCheckout: () => void
}) {
  const subscription = overview.subscription
  return <div className="billing-layout">
    <section className="billing-plan-panel">
      <div className="billing-plan-panel__heading">
        <span><ShieldCheck size={20} /></span>
        <div><small>Current plan</small><h2>{subscription.planName}</h2></div>
        <i className={`status ${subscriptionStatusClass(subscription.status)}`}>{subscription.status}</i>
      </div>
      <div className="billing-facts">
        <Fact icon={UsersRound} label="Purchased seats" value={subscription.purchasedSeats.toString()} />
        <Fact icon={CreditCard} label="Billing" value={overview.price ? `${formatMoney(overview.price.unitAmountMinor, overview.price.currency)} / user / ${overview.price.billingInterval}` : 'Not configured'} />
        <Fact icon={CalendarDays} label="Next renewal" value="Starts after purchase" />
      </div>
    </section>
    <section className="billing-purchase-panel">
      <div><small>USER SUBSCRIPTION</small><h2>Choose your capacity</h2><p>Tenant administration is always seat-free. Only users with document access consume a seat.</p></div>
      <label className="seat-stepper-label">Number of users</label>
      <div className="seat-stepper">
        <button aria-label="Decrease seats" onClick={() => onSeatsChange(Math.max(1, seats - 1))}><Minus size={17} /></button>
        <input aria-label="Number of users" type="number" min="1" max="10000" value={seats} onChange={event => onSeatsChange(Math.min(10000, Math.max(1, Number(event.target.value) || 1)))} />
        <button aria-label="Increase seats" onClick={() => onSeatsChange(Math.min(10000, seats + 1))}><Plus size={17} /></button>
      </div>
      <div className="billing-total"><span>Monthly total</span><strong>{overview.price ? formatMoney(total, overview.price.currency) : '-'}</strong><small>Billed monthly through Stripe</small></div>
      {error && <p className="form-error">{error}</p>}
      {!overview.price && <p className="form-error">No Stripe price is mapped to this plan.</p>}
      {!overview.checkoutConfigured && <p className="form-error">Stripe Checkout is not configured on this server.</p>}
      <button className="button button--primary button--full" disabled={pending || !overview.price || !overview.checkoutConfigured} onClick={onCheckout}>
        {pending ? <><LoaderCircle className="spin" size={17} />Opening secure checkout...</> : <><CreditCard size={17} />Continue to secure checkout</>}
      </button>
      <p className="billing-security"><ShieldCheck size={14} />Payment details are collected and stored by Stripe.</p>
    </section>
  </div>
}

function BillingNotice({ confirmed }: { confirmed: boolean }) {
  return <div className="billing-notice billing-notice--success">
    {confirmed ? <Check size={17} /> : <LoaderCircle className="spin" size={17} />}
    <span>{confirmed
      ? <><strong>Subscription active.</strong> Your purchased seats are ready to use.</>
      : <><strong>Payment received.</strong> Confirming your subscription with Stripe...</>}</span>
  </div>
}

function BillingError({ message }: { message?: string }) {
  return <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Billing could not be loaded</strong><p>{message}</p></div></div>
}

function Tab({ active, onClick, icon: Icon, label }: { active: boolean; onClick: () => void; icon: typeof ShieldCheck; label: string }) {
  return <button className={active ? 'active' : ''} onClick={onClick}><Icon size={16} />{label}</button>
}

function Fact({ icon: Icon, label, value }: { icon: typeof UsersRound; label: string; value: string }) {
  return <div><span><Icon size={17} /></span><p><small>{label}</small><strong>{value}</strong></p></div>
}

function Detail({ label, children }: { label: string; children: ReactNode }) {
  return <div><small>{label}</small><span>{children}</span></div>
}

function formatMoney(minor: number, currency: string) {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency: currency.toUpperCase() }).format(minor / 100)
}

function formatDate(value: string) {
  return new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' }).format(new Date(value))
}

function formatShortDate(value: string) {
  return new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric' }).format(new Date(value))
}

function subscriptionStatusClass(status: string) {
  return status === 'Active' || status === 'Trialing' ? 'status--success' : status === 'Setup' ? 'status--neutral' : status === 'PastDue' ? 'status--warning' : 'status--danger'
}
