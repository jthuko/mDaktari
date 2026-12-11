import { useEffect, useState } from 'react'
import { api, inputData, useAction } from './account-api'
import { localTime } from './visit-time'

type Report = { id: string; reporterId: string; reporterRole: string; category: string; details: string; reportedAt: string }
type Event = { id: number; actorId: string; actorRole: string; kind: string; occurredAt: string }
type Dispute = {
  id: string; openedAt: string; resolvedAt?: string; resolvedBy?: string
  outcome?: string; staffReason?: string
  visit: { id: string; startsAt: string; timeZoneId: string; profession: string; town: string; address: string }
  reports: Report[]; timeline: Event[]
}

function utc(value: string) {
  return new Date(value).toISOString().replace('T', ' ').replace(/\.\d+Z$/, ' UTC')
}

const eventLabels: Record<string, string> = {
  Requested: 'Visit requested', Confirmed: 'Clinician accepted', NoMatch: 'No match', OfferDeclined: 'Offer declined',
  ParticipantConfirmed: 'Visit confirmed by participant', DisputeOpened: 'Review opened',
  ProblemReported: 'Problem reported', DisputeResolved: 'Review resolved', Completed: 'Visit completed', Cancelled: 'Visit cancelled',
}

export default function DisputeQueue() {
  const [cases, setCases] = useState<Dispute[]>()
  const [loadError, setLoadError] = useState('')
  const { busy, error, run } = useAction()
  useEffect(() => {
    let active = true
    api<Dispute[]>('staff/disputes').then(value => { if (active) setCases(value) })
      .catch(failure => { if (active) setLoadError(failure.message) })
    return () => { active = false }
  }, [])

  return <>
    <h1>Visit dispute queue</h1>
    <p><a href="/staff/reviews">Clinician review queue</a></p>
    <button className="text-button" disabled={busy} onClick={() => void run(async () => {
      setCases(await api<Dispute[]>('staff/disputes'))
      setLoadError('')
    })}>Refresh queue</button>
    {(error || loadError) && <p role="alert">{error || loadError}</p>}
    {!cases && !loadError && <p role="status">Loading disputes…</p>}
    {cases?.length === 0 && <p>No disputes yet.</p>}
    {cases?.map(item => <article key={item.id} className="review-card">
      <h2>{item.visit.profession} visit in {item.visit.town}</h2>
      <p>Visit reference <code>{item.visit.id}</code></p>
      <p>{item.visit.address} · <time dateTime={item.visit.startsAt}>{localTime(item.visit.startsAt, item.visit.timeZoneId)}</time></p>
      <p><strong>{item.resolvedAt ? 'Review resolved' : 'Open review'}</strong> · Opened {utc(item.openedAt)}</p>
      <h3>Participant reports</h3>
      <ul>{item.reports.map(report => <li key={report.id}>
        {report.reporterRole} · {report.category === 'NoShow' ? 'No-show' : 'Other problem'} · {utc(report.reportedAt)}
        <p>{report.details}</p>
      </li>)}</ul>
      <details>
        <summary>Booking timeline</summary>
        <ol>{item.timeline.map(event => <li key={event.id}>
          {eventLabels[event.kind] ?? event.kind} · {event.actorRole} <code>{event.actorId}</code> · {utc(event.occurredAt)}
        </li>)}</ol>
      </details>
      {item.resolvedAt ? <>
        <p>{item.outcome === 'Cancelled' ? 'Visit cancelled' : 'Participant confirmation resumed'} · {utc(item.resolvedAt)}</p>
        <p>Resolved by <code>{item.resolvedBy}</code></p>
        <p><strong>Internal reason</strong> {item.staffReason}</p>
      </> : <form onSubmit={event => {
        const data = inputData(event)
        void run(async () => {
          await api('staff/disputes/' + item.id + '/resolve', 'POST', data)
          setCases(await api<Dispute[]>('staff/disputes'))
        })
      }}>
        <label>Outcome<select name="outcome"><option value="ResumeConfirmation">Resume participant confirmation</option>
          <option value="Cancelled">Cancel visit</option></select></label>
        <label>Internal reason<textarea name="reason" maxLength={2000} required /></label>
        <button className="button" disabled={busy}>Resolve review</button>
      </form>}
    </article>)}
  </>
}
