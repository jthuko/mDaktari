import { useEffect, useState } from 'react'
import { api, useAction } from './account-api'
import { localTime } from './visit-time'
import { money } from './payment-money'

export type Quote = { totalMinor: number; commissionMinor: number; clinicianMinor: number; currency: string }
export type VisitPayment = { quote: Quote; state: string }



const paymentStatus: Record<string, string> = {
  Quoted: 'Awaiting payment', Held: 'Funds held', Settled: 'Settled', Refunded: 'Fully refunded',
}

export function PaymentSummary({ payment }: { payment: VisitPayment }) {
  return <p><strong>Simulated payment</strong> · {money(payment.quote.totalMinor, payment.quote.currency)} · {paymentStatus[payment.state]}</p>
}

type StaffPayment = {
  id: string; startsAt: string; timeZoneId: string; status: string
  payment: VisitPayment; canRelease: boolean; canRefund: boolean
}

export default function StaffPayments() {
  const [rows, setRows] = useState<StaffPayment[]>()
  const [loadError, setLoadError] = useState('')
  const { error, busy, run } = useAction()
  useEffect(() => {
    let active = true
    api<StaffPayment[]>('staff/payments').then(data => { if (active) setRows(data) })
      .catch(failure => { if (active) setLoadError(failure.message) })
    return () => { active = false }
  }, [])
  function refresh(row?: StaffPayment, action?: 'release' | 'refund') {
    if (action === 'refund' && !window.confirm('Issue a full simulated refund for this booking?')) return
    void run(async () => {
      if (row && action) await api('staff/payments/' + row.id + '/' + action, 'POST')
      setRows(await api<StaffPayment[]>('staff/payments'))
      setLoadError('')
    })
  }
  return <>
    <h1>Simulated payment review</h1>
    <button className="text-button" disabled={busy} onClick={() => refresh()}>Refresh payments</button>
    {(loadError || error) && <p role="alert">{loadError || error}</p>}
    {!rows && !loadError && <p role="status">Loading simulated payments…</p>}
    {rows?.length === 0 && <p>No simulated payments to review.</p>}
    {rows?.map(row => <article className="review-card" key={row.id}>
      <h2>{localTime(row.startsAt, row.timeZoneId)}</h2>
      <p>Booking {row.id} · {row.status}</p>
      <PaymentSummary payment={row.payment} />
      <p>Clinician payout {money(row.payment.quote.clinicianMinor, row.payment.quote.currency)}
        {' · '}mDaktari commission {money(row.payment.quote.commissionMinor, row.payment.quote.currency)}</p>
      {row.payment.state === 'Held' && !row.canRelease && <p>Release requires both visit confirmations and a closed dispute, if one was reported.</p>}
      <div className="hero-actions">
        {row.canRelease && <button className="button" disabled={busy} onClick={() => refresh(row, 'release')}>Release simulated funds</button>}
        {row.canRefund && <button className="text-button" disabled={busy} onClick={() => refresh(row, 'refund')}>Issue full simulated refund</button>}
      </div>
    </article>)}
  </>
}
