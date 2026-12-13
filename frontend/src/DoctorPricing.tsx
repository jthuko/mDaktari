import { useState } from 'react'
import { api, inputData, useAction, useResource } from './account-api'

type Fees = {
  homeEnabled: boolean
  virtualEnabled: boolean
  homeMinor: number | null
  virtualMinor: number | null
  travelMinor: number
  needsCorrection: boolean
  revision: string
}

const path = 'clinician/visits/pricing'
const kes = (amount?: number | null) => amount == null ? '' : (amount / 100).toFixed(2)

export default function DoctorPricing() {
  const { data, error: loadError, setData } = useResource<{ doctor: boolean; pricing: Fees | null }>(path)
  const { busy, error, run } = useAction()
  const [saved, setSaved] = useState(false)
  if (loadError) return <p role="alert">{loadError}</p>
  if (!data?.doctor) return null
  const fees = data.pricing
  return <form key={fees?.revision} onChange={() => setSaved(false)} onSubmit={event => {
    const fields = inputData(event)
    const minor = (key: string) => fields[key] ? Math.round(Number(fields[key]) * 100) : null
    void run(async () => {
      const pricing = await api<Fees>(path, 'PUT', {
        revision: fees?.revision, homeEnabled: fields.home === 'on', virtualEnabled: fields.virtual === 'on',
        homeMinor: minor('homeFee'), virtualMinor: minor('virtualFee'), travelMinor: minor('travel') ?? 0,
      })
      setData({ doctor: true, pricing })
      setSaved(true)
    })
  }}>
    <h2>Consultation fees</h2>
    <p>For a one-hour consultation, set the virtual fee below the home fee before travel.</p>
    {fees?.needsCorrection && <p role="alert">Virtual bookings are paused. Correct the consultation fees.</p>}
    <label className="check"><input type="checkbox" name="home" defaultChecked={fees?.homeEnabled ?? true} /> Offer home visits</label>
    <label>Home consultation (KES)<input type="number" name="homeFee" min="0.01" step="0.01" defaultValue={kes(fees?.homeMinor)} /></label>
    <label>Home travel (KES)<input type="number" name="travel" min="0" step="0.01" defaultValue={kes(fees?.travelMinor ?? 0)} /></label>
    <label className="check"><input type="checkbox" name="virtual" defaultChecked={fees?.virtualEnabled} /> Offer virtual consultations</label>
    <label>Virtual consultation (KES)<input type="number" name="virtualFee" min="0.01" step="0.01" defaultValue={kes(fees?.virtualMinor)} /></label>
    <button className="button" disabled={busy}>Save consultation fees</button>
    {saved && <p role="status">Consultation fees saved.</p>}
    {error && <p role="alert">{error}</p>}
  </form>
}
