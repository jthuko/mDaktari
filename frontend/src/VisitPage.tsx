import { useEffect, useState, type FormEvent } from 'react'
import type { BookingServices } from './booking-links'
import { Prescriber } from './Prescriptions'
import DoctorPricing from './DoctorPricing'
import { api, inputData, useAction, useResource } from './account-api'
import { localTime } from './visit-time'
import { PaymentSummary, type Quote, type VisitPayment } from './SimulatedPayments'
import { money } from './payment-money'
import { FavoriteToggle, type FavoriteClinician } from './Favorites'
import { CompletionActions, type VisitCompletion } from './VisitCompletion'
import LocationFields, { type County, type ProfileResponse, type ServiceArea } from './LocationFields'

type Candidate = { id: string; name: string; isFavorite: boolean }
type Slot = { id: string; countyCode: number; startsAt: string; timeZoneId: string }
type Visit = Slot & VisitCompletion & { profession: string; town?: string; address?: string; recipientName?: string; contactPhoneNumber?: string;
  assessmentOf?: string; lowMood?: boolean; referral?: string; sessionLink?: string; isVirtual?: boolean; preferredClinicianId?: string; totalMinor?: number; sourceChannel?: string; clinician?: { id: string; name: string }; payment?: VisitPayment | null; expectedPayoutMinor?: number | null; currency?: string | null }
type Dashboard = { counselling: boolean; approved: boolean; slots: Slot[]; offers: Visit[]; assigned: Visit[] }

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
      <label>Phone number<input name="phoneNumber" type="tel" autoComplete="tel" maxLength={40}
        defaultValue={record.profile?.phoneNumber} required /></label>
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
  const { data: services, error: serviceError } = useResource<BookingServices>('booking-services')
  const [profession, setProfession] = useState<string>(() => new URLSearchParams(location.search).get('profession') ?? '')
  const [virtual, setVirtual] = useState(() => new URLSearchParams(location.search).get('virtual') === 'true')
  const service = profession || (linked?.profession === 'Counsellor' ? 'Counselling' : linked?.profession) || 'Doctor'
  const counselling = service === 'Counselling'
  const isVirtual = counselling || (service === 'Doctor' && virtual)
  const support = service === 'Caregiver' || service === 'Elderly care'
  const enabled = counselling ? services?.counselling : isVirtual ? services?.telemedicine : support ? services?.caregiver
    : ['Doctor', 'Nurse', 'Physiotherapist'].includes(service)
  function changeService(next: string) {
    setProfession(next)
    setVirtual(false)
    setSelectedId('')
    reset()
  }
  const [sessionTime, setSessionTime] = useState('')
  const [urgent, setUrgent] = useState(false)
  const { data: help } = useResource<{ guidance: string }>('urgent-help')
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
    if (urgent || !enabled) return
    setSessionTime(String(data.time))
    const search = { countryCode: isVirtual ? 'KE' : data.countryCode, countyCode: isVirtual ? 0 : Number(data.countyCode),
      lowMood: counselling && data.reason === 'lowMood', language: counselling && data.language ? data.language : null,
      profession: data.profession, localStart: data.time, isVirtual }
    void run(async () => {
      if (mode === 'Automatic') {
        const matches = await api<Candidate[]>('visits/options', 'POST', search)
        if (!matches.length) {
          reset()
          throw new Error('No eligible providers at this time. Try another appointment time.')
        }
      }
      if (mode === 'Choose' && !candidates) {
        const matches = await api<Candidate[]>('visits/options', 'POST', search)
        setCandidates(matches)
        setUnavailable(Boolean(selectedId) && !matches.some(candidate => candidate.id === selectedId))
        return
      }
      const refreshPrice = async () => {
        const result = await api<{ quote: Quote | null }>('visits/quote', 'POST', {
          ...search, clinicianId: mode === 'Choose' ? selected?.id : null,
        })
        setQuote(result.quote ?? undefined)
        return result.quote
      }
      if (!quote && await refreshPrice()) return
      try {
        await api('visits', 'POST', {
          ...search, assessmentOf: service === 'Doctor' && isVirtual ? new URLSearchParams(location.search).get('followUp') : null,
          requestKey: key, mode, town: data.town, address: data.address,
          forSomeoneElse: caregiver, recipientName: data.recipientName, contactPhoneNumber: data.contactPhoneNumber,
          authorizedCaregiver: data.authority === 'on', clinicianId: mode === 'Choose' ? selected?.id : null,
          quotedRevision: quote?.revision, quotedTotalMinor: quote?.totalMinor, quotedCurrency: quote?.currency,
        })
      } catch (failure) {
        setQuote(undefined)
        if (failure instanceof Error && failure.message.includes('price changed')) await refreshPrice()
        else reset()
        throw failure
      }
      location.assign('/visits')
    })
  }

  return <>
    <h1>{counselling ? 'Virtual Counselling' : isVirtual ? 'Request a virtual consultation' : 'Request a home visit'}</h1>
    {counselling && <section>
      <p>For immediate danger or risk of self-harm, seek urgent help now.</p>
      <button className="button" type="button" disabled={busy} onClick={() => { reset(); setUrgent(true) }}>I need urgent help</button>
      {urgent && <div role="alert"><p>{help?.guidance ?? 'In Kenya, call 999 or 112 for emergency help now.'}</p>
        <p>No appointment or payment was started by this action.</p></div>}
    </section>}
    {!counselling && <p>For non-emergency care. Your {isVirtual ? 'contact number and recipient details' : 'address, contact number, and recipient details'} are shared with the assigned clinician after confirmation.</p>}
    {loadError && <p role="alert">{loadError}</p>}
    {!account && !loadError && <p role="status">Loading your default location…</p>}
    {serviceError && <p role="alert">{serviceError}</p>}
    {services && !enabled && <p role="alert">This service is unavailable. <a href="/visits/request">Choose a home visit</a></p>}
    {account && enabled && !urgent && <form onSubmit={submit}>
      <label>Requesting for<select value={caregiver ? 'other' : 'self'} onChange={event => setCaregiver(event.target.value === 'other')}>
        <option value="self">Myself</option><option value="other">Someone I care for</option>
      </select></label>
      {caregiver && <>
        <label>Recipient name<input name="recipientName" required maxLength={160} /></label>
        <label className="check"><input name="authority" type="checkbox" required /> I have permission to request this visit.</label>
      </>}
      {counselling ? <>
        <label>Reason for booking (optional)<select name="reason" onChange={reset}>
          <option value="">Prefer not to say</option><option value="lowMood">Depression or low mood</option>
        </select></label>
        <small>This is a concern you report, not a diagnosis. We use it to match you with an eligible provider.</small>
        <label>Preferred language<select name="language" onChange={reset}>
          <option value="">Any</option><option>English</option><option>Kiswahili</option>
        </select></label>
      </> : <>
      {!isVirtual && <LocationFields initial={account.profile} onChange={reset} onLocationChange={setSelectedArea} />}
      <label>Visit contact phone number<input name="contactPhoneNumber" type="tel" autoComplete="tel" maxLength={40}
        defaultValue={account.profile?.phoneNumber} required aria-describedby="visit-contact-hint" /></label>
      <small id="visit-contact-hint">Use a number the assigned clinician can call.</small></>}
      {!isVirtual && <>
        <label>Town or neighbourhood<input name="town" required maxLength={120} /></label>
        <label>Visit address or landmark<textarea name="address" required maxLength={350} /></label>
      </>}
      <label>Service or profession<select name="profession" value={service}
        onChange={event => changeService(event.target.value)}>
        <option value="Doctor">Doctor</option>
        <option value="Nurse">Home nursing</option>
        <option value="Physiotherapist">Physiotherapy</option>
        {services?.caregiver && <>
          <option value="Caregiver">Caregiver support</option>
          <option value="Elderly care">Elderly care</option>
        </>}
        {services?.counselling && <option value="Counselling">Online counselling</option>}
      </select></label>
      {support && <div>
        <p>Caregivers provide non-clinical daily support. For nursing care, choose a nurse.</p>
        <button type="button" className="text-button" onClick={() => changeService('Nurse')}>Switch to home nursing</button>
      </div>}
      {service === 'Doctor' && <label>Consultation type<select name="visitType" value={isVirtual ? 'virtual' : 'home'}
        onChange={event => { setVirtual(event.target.value === 'virtual'); reset() }}>
        <option value="home">Home visit</option>{services?.telemedicine && <option value="virtual">Telemedicine</option>}
      </select></label>}
      <div>
        <label>Preferred date and time (local time)<input name="time" type="datetime-local" aria-describedby="visit-time-zone" required onChange={reset} /></label>
        {isVirtual ? <small id="visit-time-zone">East Africa Time (UTC+3)</small> : <TimeZoneHint id="visit-time-zone" area={area} />}
      </div>
      <fieldset>
        <legend>Clinician preference</legend>
        <label className="check"><input type="radio" name="mode" checked={mode === 'Automatic'} onChange={() => { setMode('Automatic'); reset() }} /> Find a clinician for me</label>
        <label className="check"><input type="radio" name="mode" checked={mode === 'Choose'} onChange={() => { setMode('Choose'); reset() }} /> Choose a clinician</label>
      </fieldset>
      <p>{counselling ? 'Matching uses verified credentials, language preference and availability. No home visit or travel fee applies.' : isVirtual ? 'Matches use doctor availability. No travel fee applies.' : 'Matches use county service coverage and availability for your selected time.'}</p>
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
          : <p role="status">No eligible clinicians at this time. Try a different time.</p>)}
      {quote && <p role="status">{counselling && <>Session {sessionTime.replace('T', ' ')} EAT<br /></>}Consultation {money(quote.consultationMinor ?? quote.totalMinor, 'KES')}
        {!isVirtual && <> · Travel {money(quote.travelMinor ?? 0, 'KES')}</>}
        <br /><strong>Total {money(quote.totalMinor, 'KES')}</strong></p>}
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
    <h3>{visit.isVirtual && 'Virtual '}{visit.profession}{!visit.isVirtual && ' · ' + (counties?.find(county => county.code === visit.countyCode)?.name ?? 'Kenya')}</h3>
    <p><time dateTime={visit.startsAt}>{localTime(visit.startsAt, visit.timeZoneId)}</time></p>
    {visit.status && <p><strong>{labels[visit.status]}</strong></p>}
    {visit.sessionLink && <p><a className="button" referrerPolicy="no-referrer" href={visit.sessionLink}>Join private session</a></p>}
    {visit.assessmentOf && <p>Separate visit for medication assessment</p>}
    {visit.referral && <p>{visit.referral === 'PrescriberEvaluation' ? 'Referral for medication assessment' :
      visit.referral === 'InPerson' ? 'In-person referral for an exam or tests' : visit.referral === 'FollowUp' ? 'Follow-up requested' : 'Referral for further evaluation'}</p>}
    {visit.town && <p>{visit.town} · {visit.address}</p>}
    {visit.contactPhoneNumber && <p>Visit contact <a href={'tel:' + visit.contactPhoneNumber}>{visit.contactPhoneNumber}</a></p>}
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
    <p><a href="/orders">My prescriptions</a></p>
    <div className="hero-actions"><a className="button" href="/visits/request">Request a home visit</a>
      <a href="/visits/favorites">Favorite clinicians</a>
      <button className="text-button" onClick={() => refresh()} disabled={busy}>Refresh visits</button></div>
    {(error || loadError) && <p role="alert">{error || loadError}</p>}
    {favoriteError && <p role="alert">Favorites could not be loaded. Refresh the page to try again.</p>}
    {!visits && !loadError && <p role="status">Loading your visits…</p>}
    {visits?.length === 0 && <p>You have no visits yet.</p>}
    {visits?.map(visit => <article className="review-card" key={visit.id}>
      <Details visit={visit} counties={counties} />
      {visit.referral === 'PrescriberEvaluation' && <p>
        <a href={'/visits/request?profession=Doctor&virtual=true&followUp=' + visit.id}>Request a separate doctor assessment</a>
      </p>}
      {visit.totalMinor != null && <p>Agreed total {money(visit.totalMinor, 'KES')}</p>}
      <a href={'/visits/request?' + new URLSearchParams({
        profession: visit.profession, virtual: String(!!visit.isVirtual),
        clinician: visit.clinician?.id ?? visit.preferredClinicianId ?? '',
      })}>Book again</a>
      <p>Booking reference <bdi>{visit.id}</bdi></p>
      {visit.payment && <PaymentSummary payment={visit.payment} />}
      {visit.payment?.state === 'Quoted' && visit.payment.pendingOperationId && <p role="status">Simulated hold requested. Refresh visits to check its status.</p>}
      {visit.payment?.state === 'Quoted' && !visit.payment.pendingOperationId && visit.status === 'Awaiting' &&
        <button className="button" onClick={() => refresh(visit.id, 'hold')} disabled={busy}>
          Place simulated hold for {money(visit.payment.quote.totalMinor, visit.payment.quote.currency)}
        </button>}
      {(visit.sourceChannel === 'SMS' || visit.sourceChannel === 'WhatsApp') && <p>Requested by {visit.sourceChannel}</p>}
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
    <DoctorPricing />
    <p><a href="/clinician/application">Clinician verification application</a></p>
    {(error || loadError) && <p role="alert">{error || loadError}</p>}
    {!dashboard && !loadError && <p role="status">Loading your dashboard…</p>}
    {dashboard && <>
      <h2>Service area and availability</h2>
      {dashboard.approved ? <form onSubmit={event => {
        const data = inputData(event)
        refresh(() => api(path + '/availability', 'POST', {
          counselling: dashboard.counselling, countryCode: data.countryCode, countyCode: dashboard.counselling ? 0 : Number(data.countyCode), localStart: data.time,
        }))
      }}>
        {dashboard.counselling ? <p>Publish a one-hour virtual session.</p> : <>
        <p>Add a one-hour opening in a county you serve. This is separate from your account location.</p>
        <LocationFields label="Service county" onLocationChange={setServiceArea} /></>}
        <div>
          <label>Available date and time (local time)<input name="time" type="datetime-local" aria-describedby="availability-time-zone" required /></label>
          {dashboard.counselling ? <small id="availability-time-zone">East Africa Time (UTC+3)</small> : <TimeZoneHint id="availability-time-zone" area={serviceArea} />}
        </div>
        <button className="button" disabled={busy}>Add availability</button>
      </form> : <p>Staff approval is required before you can receive offers or publish availability.</p>}
      {dashboard.slots.length > 0 && <ul>{dashboard.slots.map(slot => <li key={slot.id}>
        {slot.countyCode == null ? 'Virtual' : counties?.find(county => county.code === slot.countyCode)?.name} · {localTime(slot.startsAt, slot.timeZoneId)}
        <button className="text-button" disabled={busy} onClick={() => refresh(() => api(path + '/availability/' + slot.id, 'DELETE'))}>Remove availability</button>
      </li>)}</ul>}
      <h2>Open offers</h2>
      <button className="text-button" disabled={busy} onClick={() => refresh()}>Refresh offers</button>
      {dashboard.offers.length === 0 && <p>No offers right now.</p>}
      {dashboard.offers.map(visit => <article className="review-card" key={visit.id}>
        <Details visit={visit} counties={counties} />
        {visit.expectedPayoutMinor != null && visit.currency && <p><strong>Simulated payment</strong> · Expected payout {money(visit.expectedPayoutMinor, visit.currency)}</p>}
        <div className="hero-actions">
          {visit.profession === 'Counselling' ? <form onSubmit={event => {
            const data = inputData(event)
            refresh(() => api(path + '/' + visit.id + '/session', 'POST', data))
          }}>
            <label>Private session URL (leave blank for local simulation)<input name="link" type="url" maxLength={360} /></label>
            <button className="button" disabled={busy}>Confirm virtual session</button>
          </form> : <button className="button" disabled={busy} onClick={() => refresh(() => api(path + '/' + visit.id + '/accept', 'POST'))}>Accept offer</button>}
          <button className="text-button" disabled={busy} onClick={() => refresh(() => api(path + '/' + visit.id + '/decline', 'POST'))}>Decline offer</button>
        </div>
      </article>)}
      <h2>Assigned visits</h2>
      {dashboard.assigned.length === 0 && <p>No assigned visits yet.</p>}
      {dashboard.assigned.map(visit => <article className="review-card" key={visit.id}>
        <Details visit={visit} counties={counties} />
        {visit.payment && <p><strong>Simulated payment</strong> · Clinician payout {money(visit.payment.quote.clinicianMinor, visit.payment.quote.currency)}</p>}
        {visit.isVirtual && <>
          {visit.lowMood && <p>Patient-reported concern: Depression or low mood</p>}
          {!visit.referral && (visit.status === 'Confirmed' || visit.status === 'Completed') && <form onSubmit={event => {
            const data = inputData(event)
            refresh(() => api(path + '/' + visit.id + '/referral', 'POST', data))
          }}>
            <label>Referral<select name="kind"><option value="Evaluation">Further evaluation</option>
              <option value="InPerson">In-person examination or tests</option>
              <option value="FollowUp">Follow-up</option>
              <option value="PrescriberEvaluation">Medication evaluation by a qualified prescriber</option></select></label>
            <button className="button" disabled={busy}>Record referral</button>
          </form>}
        </>}
        {visit.isVirtual && visit.profession === 'Doctor' && (visit.status === 'Confirmed' || visit.status === 'Completed') &&
          new Date(visit.startsAt).getTime() <= Date.now() && <Prescriber visitId={visit.id} />}
        <CompletionActions visit={visit} side="clinician" refresh={async () => setData(await api<Dashboard>(path))} />
      </article>)}
    </>}
  </>
}
