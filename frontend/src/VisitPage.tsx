import { useEffect, useState, type FormEvent } from 'react'
import { api, inputData, useAction, useResource } from './account-api'
import { localTime } from './visit-time'
import { PaymentSummary, type Quote, type VisitPayment } from './SimulatedPayments'
import { money } from './payment-money'
import { FavoriteToggle, type FavoriteClinician } from './Favorites'
import { CompletionActions, type VisitCompletion } from './VisitCompletion'
import LocationFields, { type County, type ProfileResponse, type ServiceArea } from './LocationFields'

type Candidate = { id: string; name: string; isFavorite: boolean }
type Slot = { id: string; countyCode: number; startsAt: string; timeZoneId: string }
type Visit = Slot & VisitCompletion & { profession: string; town?: string; address?: string; recipientName?: string;
  clinician?: { id: string; name: string }; payment?: VisitPayment | null; expectedPayoutMinor?: number | null; currency?: string | null }
type Dashboard = { approved: boolean; slots: Slot[]; offers: Visit[]; assigned: Visit[] }

const labels: Record<string, string> = {
  Awaiting: 'Awaiting a clinician', Confirmed: 'Confirmed', Cancelled: 'Cancelled', NoMatch: 'No match',
  Completed: 'Completed', Disputed: 'Under staff review',
}
export function TimeZoneHint({ area, id }: { area: ServiceArea | null; id: string }) {
  const path = area ? 'coverage/time-zone?' + new URLSearchParams({
    countryCode: area.countryCode, countyCode: String(area.countyCode),
  }) : null
  const [zone, setZone] = useState<{ path: string; label: string }>()
  useEffect(() => {
    if (!path) return
    let active = true
    api<{ label: string }>(path).then(result => {
      if (active) setZone({ path, label: result.label })
    }).catch(() => {
      if (active) setZone({ path, label: '' })
    })
    return () => { active = false }
  }, [path])

  return <small id={id} aria-live="polite">
    {!area ? 'Choose the visit location to see its time zone.'
      : zone?.path !== path ? 'Checking the local time zone…'
      : zone.label ? 'Times shown in ' + zone.label + '.'
      : 'The service time zone could not be loaded.'}
  </small>
}



export function ProfileForm() {
  const { data: record, setData, error: loadError } = useResource<ProfileResponse>('account/profile')
  const { error, busy, run } = useAction()
  const [saved, setSaved] = useState(false)
  return <>
    {loadError && <p role="alert">{loadError}</p>}
    {!record && !loadError && <p role="status">Loading your profile…</p>}
    {record && <form onSubmit={event => {
      const data = inputData(event)
      void run(async () => {
        await api('account/profile', 'PUT', { ...data, countyCode: Number(data.countyCode) })
        setData(await api<ProfileResponse>('account/profile'))
        setSaved(true)
      })
    }}>
      <p>Sign-in email {record.email}</p>
      {!record.profile && <p>Complete your default location by choosing a country and county.</p>}
      <label>Display name<input name="displayName" defaultValue={record.profile?.displayName} maxLength={120} /></label>
      <LocationFields initial={record.profile} />
      <button className="button" disabled={busy}>Save profile</button>
    </form>}
    {saved && <p role="status">Profile saved.</p>}
    {error && <p role="alert">{error}</p>}
  </>
}

export function RequestVisit() {
  const { data: account, error: loadError } = useResource<ProfileResponse>('account/profile')
  const [selectedArea, setSelectedArea] = useState<ServiceArea | null | undefined>()
  const area = selectedArea === undefined ? account?.profile ?? null : selectedArea
  const { error, busy, run } = useAction()
  const [linkedId] = useState(() => new URLSearchParams(location.search).get('clinician') ?? '')
  const { data: favorites } = useResource<FavoriteClinician[]>('visits/favorites')
  const linked = favorites?.find(clinician => clinician.id === linkedId)
  const [mode, setMode] = useState(linkedId ? 'Choose' : 'Automatic')
  const [selectedId, setSelectedId] = useState(linkedId)
  const [profession, setProfession] = useState<string>()
  const [unavailable, setUnavailable] = useState(false)
  const [caregiver, setCaregiver] = useState(false)
  const [candidates, setCandidates] = useState<Candidate[]>()
  const [key] = useState(() => crypto.randomUUID())
  const [quote, setQuote] = useState<Quote>()
  const reset = () => { setCandidates(undefined); setQuote(undefined); setUnavailable(false) }
  const selected = candidates?.find(candidate => candidate.id === selectedId)

  function updateFavorite(id: string, saved: boolean) {
    setCandidates(previous => previous?.map(candidate => candidate.id === id ? { ...candidate, isFavorite: saved } : candidate)
      .sort((first, second) => Number(second.isFavorite) - Number(first.isFavorite) || first.name.localeCompare(second.name)))
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    const data = inputData(event)
    const search = { countryCode: data.countryCode, countyCode: Number(data.countyCode),
      profession: data.profession, localStart: data.time }
    void run(async () => {
      if (mode === 'Choose' && !candidates) {
        const matches = await api<Candidate[]>('visits/options', 'POST', search)
        setCandidates(matches)
        setUnavailable(Boolean(selectedId) && !matches.some(candidate => candidate.id === selectedId))
        return
      }
      if (!quote) {
        const result = await api<{ quote: Quote | null }>('visits/quote?profession=' + encodeURIComponent(String(search.profession)))
        if (result.quote) { setQuote(result.quote); return }
      }
      try {
        await api('visits', 'POST', {
          ...search, requestKey: key, mode, town: data.town, address: data.address,
          forSomeoneElse: caregiver, recipientName: data.recipientName,
          authorizedCaregiver: data.authority === 'on', clinicianId: mode === 'Choose' ? selected?.id : null,
          quotedTotalMinor: quote?.totalMinor, quotedCurrency: quote?.currency,
        })
      } catch (failure) {
        reset()
        throw failure
      }
      location.assign('/visits')
    })
  }

  return <>
    <h1>Request a home visit</h1>
    <p>For non-emergency care. Your address and recipient details are shared with the assigned clinician after confirmation.</p>
    {loadError && <p role="alert">{loadError}</p>}
    {!account && !loadError && <p role="status">Loading your default location…</p>}
    {account && <form onSubmit={submit}>
      <label>Requesting for<select value={caregiver ? 'other' : 'self'} onChange={event => setCaregiver(event.target.value === 'other')}>
        <option value="self">Myself</option><option value="other">Someone I care for</option>
      </select></label>
      {caregiver && <>
        <label>Recipient name<input name="recipientName" required maxLength={160} /></label>
        <label className="check"><input name="authority" type="checkbox" required /> I have permission to request this visit.</label>
      </>}
      <LocationFields initial={account.profile} onChange={reset} onLocationChange={setSelectedArea} />
      <label>Town or neighbourhood<input name="town" required maxLength={120} /></label>
      <label>Visit address or landmark<textarea name="address" required maxLength={350} /></label>
      <label>Profession<select name="profession" value={profession ?? linked?.profession ?? 'Doctor'}
        onChange={event => { setProfession(event.target.value); reset() }}><option>Doctor</option><option>Nurse</option><option>Physiotherapist</option></select></label>
      <div>
        <label>Preferred date and time (local time)<input name="time" type="datetime-local" aria-describedby="visit-time-zone" required onChange={reset} /></label>
        <TimeZoneHint id="visit-time-zone" area={area} />
      </div>
      <fieldset>
        <legend>Clinician preference</legend>
        <label className="check"><input type="radio" name="mode" checked={mode === 'Automatic'} onChange={() => { setMode('Automatic'); reset() }} /> Find a clinician for me</label>
        <label className="check"><input type="radio" name="mode" checked={mode === 'Choose'} onChange={() => { setMode('Choose'); reset() }} /> Choose a clinician</label>
      </fieldset>
      <p>Matches use county service coverage and availability for your selected time.</p>
      {mode === 'Choose' && linked && !candidates && <p>Selected clinician <strong>{linked.name}</strong>. Choose a location and time, then check their availability.</p>}
      {mode === 'Choose' && unavailable &&
        <p role="status">{linked?.id === selectedId ? linked.name : 'The selected clinician'} is unavailable for this visit.
          {' '}Choose another clinician, change the time or location, or ask mDaktari to find one.</p>}
      {mode === 'Choose' && (candidates === undefined
        ? <button className="button" disabled={busy}>Find available clinicians</button>
        : candidates.length > 0
          ? <fieldset>
            <legend>Available clinicians</legend>
            {candidates.map(candidate => <div key={candidate.id} className="hero-actions">
              <label className="check"><input type="radio" name="clinicianId" value={candidate.id} checked={selectedId === candidate.id}
                onChange={() => { setSelectedId(candidate.id); setUnavailable(false); setQuote(undefined) }} required />
                {candidate.name}{candidate.isFavorite ? ' (Favorite)' : ''}</label>
              <FavoriteToggle clinician={candidate} saved={candidate.isFavorite} onChange={saved => updateFavorite(candidate.id, saved)} />
            </div>)}
          </fieldset>
          : <p role="status">No eligible clinicians at this time. Choose another time or county.</p>)}
      {quote && <p role="status"><strong>Simulated payment</strong> · Total {money(quote.totalMinor, quote.currency)}.
        {' '}You can place the simulated hold from My visits.</p>}
      {(mode === 'Automatic' || Boolean(selected)) && <button className="button" disabled={busy}>
        {quote ? 'Agree to total and request visit' : 'Continue with visit request'}
      </button>}
    </form>}
    {error && <p role="alert">{error}</p>}
    <a href="/visits">My visits</a>
  </>
}

function Details({ visit, counties }: { visit: Visit; counties?: County[] }) {
  return <>
    <h3>{visit.profession} · {counties?.find(county => county.code === visit.countyCode)?.name ?? 'Kenya'}</h3>
    <p><time dateTime={visit.startsAt}>{localTime(visit.startsAt, visit.timeZoneId)}</time></p>
    {visit.status && <p><strong>{labels[visit.status]}</strong></p>}
    {visit.town && <p>{visit.town} · {visit.address}</p>}
    {visit.recipientName && <p>Requested for {visit.recipientName}</p>}
  </>
}

export function MyVisits() {
  const { data: visits, setData, error: loadError } = useResource<Visit[]>('visits')
  const { data: favorites, setData: setFavorites, error: favoriteError } = useResource<Array<{ id: string }>>('visits/favorites')
  const { data: counties } = useResource<County[]>('coverage/counties')
  const { error, busy, run } = useAction()
  function refresh(visitId?: string, action?: 'hold' | 'cancel') {
    void run(async () => {
      if (visitId && action) await api('visits/' + visitId + '/' + action, 'POST')
      setData(await api<Visit[]>('visits'))
    })
  }
  return <>
    <h1>My visits</h1>
    <div className="hero-actions"><a className="button" href="/visits/request">Request a home visit</a>
      <a href="/visits/favorites">Favorite clinicians</a>
      <button className="text-button" onClick={() => refresh()} disabled={busy}>Refresh visits</button></div>
    {(error || loadError) && <p role="alert">{error || loadError}</p>}
    {favoriteError && <p role="alert">Favorites could not be loaded. Refresh the page to try again.</p>}
    {!visits && !loadError && <p role="status">Loading your visits…</p>}
    {visits?.length === 0 && <p>You have no visits yet.</p>}
    {visits?.map(visit => <article className="review-card" key={visit.id}>
      <Details visit={visit} counties={counties} />
      {visit.payment && <PaymentSummary payment={visit.payment} />}
      {visit.payment?.state === 'Quoted' && visit.payment.pendingOperationId && <p role="status">Simulated hold requested. Refresh visits to check its status.</p>}
      {visit.payment?.state === 'Quoted' && !visit.payment.pendingOperationId && visit.status === 'Awaiting' &&
        <button className="button" onClick={() => refresh(visit.id, 'hold')} disabled={busy}>
          Place simulated hold for {money(visit.payment.quote.totalMinor, visit.payment.quote.currency)}
        </button>}
      {visit.clinician && <p>Clinician {visit.clinician.name}</p>}
      {visit.clinician && favorites && new Date(visit.startsAt).getTime() <= Date.now() &&
        <FavoriteToggle clinician={visit.clinician} saved={favorites.some(row => row.id === visit.clinician?.id)}
          onChange={saved => {
            const id = visit.clinician!.id
            setFavorites(rows => saved ? [...(rows ?? []), { id }] : rows?.filter(row => row.id !== id))
          }} />}
      <CompletionActions visit={visit} side="patient" refresh={async () => setData(await api<Visit[]>('visits'))} />
      {visit.status && ['Awaiting', 'Confirmed'].includes(visit.status) && new Date(visit.startsAt).getTime() > Date.now() &&
        <button className="text-button" onClick={() => refresh(visit.id, 'cancel')} disabled={busy}>Cancel visit</button>}
    </article>)}
  </>
}

export function ClinicianOffers() {
  const path = 'clinician/visits'
  const [serviceArea, setServiceArea] = useState<ServiceArea | null>(null)
  const { data: dashboard, setData, error: loadError } = useResource<Dashboard>(path)
  const { data: counties } = useResource<County[]>('coverage/counties')
  const { error, busy, run } = useAction()
  function refresh(action?: () => Promise<unknown>) {
    void run(async () => {
      await action?.()
      setData(await api<Dashboard>(path))
    })
  }
  return <>
    <h1>Clinician offers</h1>
    <p><a href="/clinician/application">Clinician verification application</a></p>
    {(error || loadError) && <p role="alert">{error || loadError}</p>}
    {!dashboard && !loadError && <p role="status">Loading your dashboard…</p>}
    {dashboard && <>
      <h2>Service area and availability</h2>
      {dashboard.approved ? <form onSubmit={event => {
        const data = inputData(event)
        refresh(() => api(path + '/availability', 'POST', {
          countryCode: data.countryCode, countyCode: Number(data.countyCode), localStart: data.time,
        }))
      }}>
        <p>Add a one-hour opening in a county you serve. This is separate from your account location.</p>
        <LocationFields label="Service county" onLocationChange={setServiceArea} />
        <div>
          <label>Available date and time (local time)<input name="time" type="datetime-local" aria-describedby="availability-time-zone" required /></label>
          <TimeZoneHint id="availability-time-zone" area={serviceArea} />
        </div>
        <button className="button" disabled={busy}>Add availability</button>
      </form> : <p>Staff approval is required before you can receive offers or publish availability.</p>}
      {dashboard.slots.length > 0 && <ul>{dashboard.slots.map(slot => <li key={slot.id}>
        {counties?.find(county => county.code === slot.countyCode)?.name} · {localTime(slot.startsAt, slot.timeZoneId)}
        <button className="text-button" disabled={busy} onClick={() => refresh(() => api(path + '/availability/' + slot.id, 'DELETE'))}>Remove availability</button>
      </li>)}</ul>}
      <h2>Open offers</h2>
      <button className="text-button" disabled={busy} onClick={() => refresh()}>Refresh offers</button>
      {dashboard.offers.length === 0 && <p>No offers right now.</p>}
      {dashboard.offers.map(visit => <article className="review-card" key={visit.id}>
        <Details visit={visit} counties={counties} />
        {visit.expectedPayoutMinor != null && visit.currency && <p><strong>Simulated payment</strong> · Expected payout {money(visit.expectedPayoutMinor, visit.currency)}</p>}
        <div className="hero-actions">
          <button className="button" disabled={busy} onClick={() => refresh(() => api(path + '/' + visit.id + '/accept', 'POST'))}>Accept offer</button>
          <button className="text-button" disabled={busy} onClick={() => refresh(() => api(path + '/' + visit.id + '/decline', 'POST'))}>Decline offer</button>
        </div>
      </article>)}
      <h2>Assigned visits</h2>
      {dashboard.assigned.length === 0 && <p>No assigned visits yet.</p>}
      {dashboard.assigned.map(visit => <article className="review-card" key={visit.id}>
        <Details visit={visit} counties={counties} />
        {visit.payment && <p><strong>Simulated payment</strong> · Clinician payout {money(visit.payment.quote.clinicianMinor, visit.payment.quote.currency)}</p>}
        <CompletionActions visit={visit} side="clinician" refresh={async () => setData(await api<Dashboard>(path))} />
      </article>)}
    </>}
  </>
}
