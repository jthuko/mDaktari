import { useState } from 'react'
import { api, inputData, useAction, useResource } from './account-api'

const fields = {
  patientName: 'Verified patient name', medication: 'Medication', strength: 'Strength', form: 'Form',
  dose: 'Dose', route: 'Route', frequency: 'Frequency', duration: 'Duration (if applicable)',
  unit: 'Quantity unit', instructions: 'Patient instructions',
}
type Line = Record<keyof typeof fields, string> & { quantity: number; expiresAt: string }
type Order = {
  id: string; visitId: string; replacesId?: string; state: string; prescriber: string; credential: string
  issuedAt?: string; signature?: string; line: Line; pharmacyId: string; filled: number
  history: { kind: string; at: string; quantity: number }[]
}
type Inbox = {
  orders: Order[]; allowed?: boolean; notices?: string[]
  pharmacies: { id: string; name: string; address: string }[]
}
const root = 'clinician/visits/orders'
const caution = 'Local simulator only. No legally valid signature, real dispensing or payment.'
const actionable = (order: Order) => ['Issued', 'Partially filled'].includes(order.state)

function Summary({ order, inbox }: { order: Order; inbox: Inbox }) {
  const pharmacy = inbox.pharmacies.find(p => p.id === order.pharmacyId)
  return <>
    <h3>{order.issuedAt ? 'Prescription issued' : 'Draft for review'}</h3>
    <p><strong>{order.state}</strong> · {order.id}</p>
    <p>Visit {order.visitId}</p>
    {order.replacesId && <p>Replacement for {order.replacesId}</p>}
    <p>Prescriber {order.prescriber} · {order.credential}</p>
    <dl>{Object.entries(fields).map(([key, label]) => <div key={key}>
      <dt>{label}</dt><dd>{order.line[key as keyof Line] || '—'}</dd>
    </div>)}</dl>
    <p>Quantity {order.line.quantity} {order.line.unit} · Dispensed {order.filled} · No repeats</p>
    <p>Expires {new Date(order.line.expiresAt).toLocaleString()}</p>
    <p>Pickup at {pharmacy?.name} · {pharmacy?.address}</p>
    {order.signature && <p style={{ overflowWrap: 'anywhere' }}>Simulator fingerprint {order.signature}</p>}
    {order.history.map((e, i) => <p key={i}>{new Date(e.at).toLocaleString()} · {e.kind} {e.quantity || ''}</p>)}
  </>
}

function Draft({ visitId, inbox, previous, reload }: {
  visitId: string; inbox: Inbox; previous?: Order; reload: () => Promise<void>
}) {
  const { run, error, busy } = useAction()
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  return <details>
    <summary>{previous ? 'Draft replacement' : 'Draft a prescription'}</summary>
    <form autoComplete="off" onSubmit={event => {
      const form = event.currentTarget
      const data = inputData(event)
      const { pharmacyId, ...line } = data
      void run(async () => {
        await api(root, 'POST', { visitId, requestId, pharmacyId, replacesId: previous?.id,
          line: { ...line, quantity: Number(line.quantity), expiresAt: new Date(String(line.expiresAt)).toISOString() } })
        await reload()
        setRequestId(crypto.randomUUID())
        form.reset()
        form.closest('details')?.removeAttribute('open')
      })
    }}>
      <p>Use synthetic data only. Enter a new quantity accounting for any previous fills.</p>
      {Object.entries(fields).map(([key, label]) => <label key={key}>{label}
        <input name={key} required={key !== 'duration'} maxLength={key === 'instructions' ? 1500 : key === 'duration' ? 100 : 160} />
      </label>)}
      <label>Quantity<input name="quantity" type="number" min="1" max="100000" required /></label>
      <label>Expiry (your local time)<input name="expiresAt" type="datetime-local" required /></label>
      <label>Pickup pharmacy<select name="pharmacyId" required defaultValue="">
        <option value="" disabled>Choose with patient</option>
        {inbox.pharmacies.map(p => <option key={p.id} value={p.id}>{p.name} · {p.address}</option>)}
      </select></label>
      <button className="button" disabled={busy}>Save for review</button>
      {error && <p role="alert">{error}</p>}
    </form>
  </details>
}

export function Prescriber({ visitId }: { visitId: string }) {
  const { data, setData, error: loadError } = useResource<Inbox>(root)
  const { run, error, busy } = useAction()
  const reload = async () => setData(await api<Inbox>(root))
  if (!data) return loadError ? <p role="status">Local prescribing unavailable.</p> : null
  return <section>
    <p>{caution}</p>
    {data.allowed ? <Draft visitId={visitId} inbox={data} reload={reload} /> : <p>Current virtual prescribing authorization required.</p>}
    {data.orders.filter(o => o.visitId === visitId).map(o => <article key={o.id} className="review-card">
      <Summary order={o} inbox={data} />
      {data.allowed && o.state === 'Draft' && <form onSubmit={event => {
        event.preventDefault()
        void run(async () => { await api(root + '/' + o.id + '/issue', 'POST', { reviewed: true, assessed: true }); await reload() })
      }}>
        <label className="check"><input type="checkbox" required /> I assessed the intended patient in this encounter.</label>
        <label className="check"><input type="checkbox" required /> I reviewed and approve this entire draft and pickup destination.</label>
        <button className="button" disabled={busy}>Issue simulated prescription</button>
      </form>}
      {actionable(o) && <>
        {data.allowed && <Draft visitId={visitId} inbox={data} previous={o} reload={reload} />}
        <button className="text-button" disabled={busy} onClick={() => {
          if (window.confirm('Cancel this prescription and prevent further dispensing?'))
            void run(async () => { await api(root + '/' + o.id + '/cancel', 'POST'); await reload() })
        }}>Cancel prescription</button>
      </>}
    </article>)}
    {error && <p role="alert">{error}</p>}
  </section>
}

function Dispense({ order, reload }: { order: Order; reload: () => Promise<void> }) {
  const { busy, error, run } = useAction()
  const [requestId] = useState(() => crypto.randomUUID())
  return <form onSubmit={event => {
    const data = inputData(event)
    void run(async () => {
      await api('pickup/' + order.id + '/dispense', 'POST', {
        requestId, expectedFilled: order.filled, quantity: Number(data.quantity), verified: true,
      })
      await reload()
    })
  }}>
    <label>Quantity handed over<input name="quantity" type="number" min="1" max={order.line.quantity - order.filled} required /></label>
    <label className="check"><input type="checkbox" required /> I verified identity, order and simulated handover.</label>
    <button className="button" disabled={busy}>Record simulated dispensing</button>
    {error && <p role="alert">{error}</p>}
  </form>
}

export function Orders({ pharmacy = false }: { pharmacy?: boolean }) {
  const path = pharmacy ? 'pickup' : 'visits/orders'
  const { data, setData, error } = useResource<Inbox>(path)
  const reload = async () => setData(await api<Inbox>(path))
  return <>
    <h1>{pharmacy ? 'Pharmacy pickup' : 'My prescriptions'}</h1>
    <p>{caution}</p>
    <button className="text-button" onClick={() => location.reload()}>Refresh status</button>
    {error && <p role="alert">{error}</p>}
    {data?.notices?.length ? <p role="status">You have private updates.</p> : null}
    {data?.orders.length === 0 && <p>No prescriptions issued.</p>}
    {data?.orders.map(o => <article className="review-card" key={o.id}>
      <Summary order={o} inbox={data} />
      {pharmacy && actionable(o) && <Dispense key={o.filled} order={o} reload={reload} />}
    </article>)}
  </>
}

export function PrivateUpdate() {
  const [ticket] = useState(() => location.hash.slice(1))
  const [sent, setSent] = useState(false)
  const [data, setData] = useState<Inbox>()
  const { run, busy, error } = useAction()
  return <>
    <h1>Private update</h1>
    {data ? <>
      <p>{caution}</p>
      {data.orders.map(o => <Summary key={o.id} order={o} inbox={data} />)}
      <button className="button" onClick={() => location.replace('/')}>Close private update</button>
    </> : <>
      <button className="button" disabled={busy} onClick={() => void run(async () => {
        await api('pickup/challenge', 'POST', { ticket })
        setSent(true)
      })}>Send code to original conversation</button>
      {sent && <form onSubmit={event => {
        const { code } = inputData(event)
        void run(async () => setData(await api<Inbox>('pickup/verify', 'POST', { ticket, code })))
      }}>
        <label>One-time code<input name="code" inputMode="numeric" pattern="[0-9]{6}" required /></label>
        <button className="button" disabled={busy}>Verify and view</button>
      </form>}
      {error && <p role="alert">Check the invitation and code. Access may have expired.</p>}
    </>}
  </>
}
