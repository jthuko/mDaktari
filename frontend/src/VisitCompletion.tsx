import { useState } from 'react'
import { api, inputData, useAction } from './account-api'

export type VisitReview = {
  status: 'Open' | 'Resolved'
  outcome?: 'ResumeConfirmation' | 'Cancelled'
  resolvedAt?: string
}

export type VisitCompletion = {
  id: string
  status?: string
  patientConfirmedAt?: string
  clinicianConfirmedAt?: string
  completionEligibleAt?: string
  review?: VisitReview
}

export function CompletionActions({ visit, side, refresh }: {
  visit: VisitCompletion
  side: 'patient' | 'clinician'
  refresh: () => Promise<void>
}) {
  const [reportKey, setReportKey] = useState<string>()
  const { error, busy, run } = useAction()
  const path = (side === 'patient' ? 'visits/' : 'clinician/visits/') + visit.id
  const eligible = Boolean(visit.completionEligibleAt && Date.parse(visit.completionEligibleAt) <= Date.now())
  const ownConfirmed = side === 'patient' ? visit.patientConfirmedAt : visit.clinicianConfirmedAt
  const canReport = eligible && ['Confirmed', 'Completed', 'Disputed'].includes(visit.status ?? '')

  return <>
    {visit.review?.status === 'Open' && <p role="status">Staff review is open. Completion is paused.</p>}
    {visit.review?.status === 'Resolved' && <p role="status">
      {visit.review.outcome === 'Cancelled' ? 'Staff review resolved. The visit was cancelled.'
        : visit.status === 'Completed' ? 'Staff review resolved. Both participants confirmed the visit.'
          : 'Staff review resolved. Participant confirmations are still required for completion.'}
    </p>}
    {['Confirmed', 'Completed', 'Disputed'].includes(visit.status ?? '') &&
      <ul>
        <li>Patient or caregiver: {visit.patientConfirmedAt ? 'Confirmed' : 'Confirmation pending'}</li>
        <li>Clinician: {visit.clinicianConfirmedAt ? 'Confirmed' : 'Confirmation pending'}</li>
      </ul>}
    {visit.status === 'Confirmed' && !eligible && <p>Completion opens at the scheduled visit time.</p>}
    {visit.status === 'Confirmed' && eligible && !ownConfirmed && <button className="button" disabled={busy}
      onClick={() => void run(async () => { await api(path + '/complete', 'POST'); await refresh() })}>
      {side === 'patient' ? 'Confirm visit happened' : 'Mark visit complete'}
    </button>}
    {canReport && !reportKey && <button className="text-button" disabled={busy}
      onClick={() => setReportKey(crypto.randomUUID())}>Report a problem</button>}
    {canReport && reportKey && <form onSubmit={event => {
      const data = inputData(event)
      void run(async () => {
        await api(path + '/reports', 'POST', { ...data, requestKey: reportKey })
        await refresh()
        setReportKey(undefined)
      })
    }}>
      <label>Issue<select name="category"><option value="NoShow">No-show</option><option value="Other">Other problem</option></select></label>
      <label>What happened?<textarea name="details" maxLength={2000} required /></label>
      <button className="button" disabled={busy}>Send report to staff</button>
      <button type="button" className="text-button" onClick={() => setReportKey(undefined)} disabled={busy}>Close report form</button>
    </form>}
    {error && <p role="alert">{error}</p>}
  </>
}
