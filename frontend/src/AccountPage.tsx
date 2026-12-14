import { useEffect, useState } from 'react'

import { api, useAction, inputData } from './account-api'
import { bookingLink } from './booking-links'
import LocationFields, { type ProfileResponse } from './LocationFields'
import DisputeQueue from './DisputeQueue'
import StaffPayments from './SimulatedPayments'
import PhoneBooking from './PhoneBooking'
import Favorites from './Favorites'
import { Orders, PrivateUpdate } from './Prescriptions'
import PhoneLinkPanel from './PhoneLinkPanel'
import { ProfileForm, RequestVisit, MyVisits, ClinicianOffers } from './VisitPage'

export type Session = { signedIn: boolean; role: string | null; mfa: boolean }
type County = { code: number; name: string }
type Application = {
  id: string; legalName: string; category: string; regulator: string; licenseNumber: string
  countyCode: number; supportingInformation?: string; status: string; version: string; verified: boolean
  decisions: { decision: string; reason: string; decidedAt: string }[]
}

async function goToAccount() {
  const session = await api<Session>('account/session')
  if (session.role === 'Patient' && new URLSearchParams(location.search).get('next') === 'request') {
    location.assign(bookingLink('/visits/request'))
    return
  }
  location.assign(session.role === 'Staff' ? (session.mfa ? '/staff/reviews' : '/staff/mfa')
    : session.role === 'Clinician' ? '/clinician/application' : '/account')
}

function AccountForm({ register }: { register: boolean }) {
  const [challenge, setChallenge] = useState(false)
  const { error, busy, run } = useAction()
  return (
    <>
      <h1>{register ? 'Create an account' : challenge ? 'Verify your sign-in' : 'Sign in'}</h1>
      <form onSubmit={event => {
        const data = inputData(event)
        void run(async () => {
          if (challenge) {
            await api('account/challenge', 'POST', { code: data.code, recovery: data.recovery === 'on' })
            await goToAccount()
          } else if (register) {
            await api('account/register', 'POST', { ...data, countyCode: Number(data.countyCode) })
            location.assign(new URLSearchParams(location.search).get('next') === 'request' ? bookingLink('/sign-in') : '/sign-in')
          } else {
            const result = await api<{ challenge: boolean }>('account/login', 'POST', data)
            if (result.challenge) setChallenge(true)
            else await goToAccount()
          }
        })
      }}>
        {challenge ? <>
          <label>Authenticator or recovery code<input name="code" autoComplete="one-time-code" required /></label>
          <label className="check"><input type="checkbox" name="recovery" /> Use a recovery code</label>
        </> : <>
          {register && <label>Account type<select name="role" defaultValue={new URLSearchParams(location.search).get('role') === 'clinician' ? 'Clinician' : 'Patient'}><option>Patient</option><option>Clinician</option></select></label>}
          <label>Email<input type="email" name="email" autoComplete="username" maxLength={254} required /></label>
          <label>Password<input type="password" name="password" maxLength={128} minLength={register ? 12 : undefined}
            autoComplete={register ? 'new-password' : 'current-password'} required /></label>
          {register && <>
            <label>Phone number<input name="phoneNumber" type="tel" autoComplete="tel" maxLength={40} required /></label>
            <LocationFields />
          </>}{register && <p>Use at least 12 characters with uppercase and lowercase letters, a number, and a symbol.</p>}
        </>}
        <button className="button" disabled={busy}>{register ? 'Register' : challenge ? 'Verify sign-in' : 'Sign in'}</button>
      </form>
      {error && <p role="alert">{error}</p>}
      <p>{register ? <a href={new URLSearchParams(location.search).get('next') === 'request' ? bookingLink('/sign-in') : '/sign-in'}>Already registered? Sign in</a> : !challenge && <a href={new URLSearchParams(location.search).get('next') === 'request' ? bookingLink('/register') : '/register'}>Create an account</a>}</p>
    </>
  )
}

function Enrollment() {
  const [key, setKey] = useState('')
  const [codes, setCodes] = useState<string[]>([])
  const { busy, error, run } = useAction()
  return <>
    <h1>Set up staff MFA</h1>
    {codes.length ? <>
      <p>Save these one-time recovery codes somewhere secure. You’ll need to sign in again.</p>
      <ul className="recovery-codes">{codes.map(code => <li key={code}><code>{code}</code></li>)}</ul>
      <a className="button" href="/sign-in">Continue to sign-in</a>
    </> : key ? <>
      <p>Add a time-based account in your authenticator app and enter this setup key manually.</p>
      <p><code data-testid="authenticator-key">{key}</code></p>
      <form onSubmit={event => {
        const data = inputData(event)
        void run(async () => setCodes((await api<{ recoveryCodes: string[] }>('account/enrollment/confirm', 'POST', data)).recoveryCodes))
      }}>
        <label>Authenticator code<input name="code" inputMode="numeric" autoComplete="one-time-code" required /></label>
        <button className="button" disabled={busy}>Confirm setup</button>
      </form>
    </> : <button className="button" disabled={busy}
      onClick={() => void run(async () => setKey((await api<{ key: string }>('account/enrollment/key', 'POST')).key))}>Get setup key</button>}
    {error && <p role="alert">{error}</p>}
  </>
}

const statusLabels: Record<string, string> = {
  Submitted: 'Submitted for review', Approved: 'Approved and verified',
  Rejected: 'Rejected', CorrectionsRequested: 'Corrections requested',
}

function Decisions({ application }: { application: Application }) {
  return application.decisions.length > 0 && <ul className="decision-history">
    {application.decisions.map(decision => <li key={decision.decidedAt}>
      <strong>{statusLabels[decision.decision]}</strong> · <time dateTime={decision.decidedAt}>
        {new Intl.DateTimeFormat('en-KE', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Africa/Nairobi' }).format(new Date(decision.decidedAt))} EAT
      </time><p>{decision.reason}</p>
    </li>)}
  </ul>
}

function ClinicianForm() {
  const [result, setResult] = useState<{ application: Application | null; counties: County[]; defaultCounty?: number }>()
  const [notice, setNotice] = useState('')
  const { busy, error, run } = useAction()

  async function load() {
    const [record, counties, profile] = await Promise.all([api<{ application: Application | null }>('clinician/application'), api<County[]>('coverage/counties'), api<ProfileResponse>('account/profile')])
    setResult({ ...record, counties, defaultCounty: profile.profile?.countyCode })
  }

  useEffect(() => {
    let active = true
    Promise.all([api<{ application: Application | null }>('clinician/application'), api<County[]>('coverage/counties'), api<ProfileResponse>('account/profile')])
      .then(([record, counties, profile]) => { if (active) setResult({ ...record, counties, defaultCounty: profile.profile?.countyCode }) })
      .catch(() => { if (active) setNotice('Unable to load your application. Reload to try again.') })
    return () => { active = false }
  }, [])

  const application = result?.application
  return <>
    <h1>Clinician application</h1><p><a href="/clinician/offers">Availability and offers</a></p>
    {notice && <p role="status">{notice}</p>}
    {!result && !notice && <p role="status">Loading your application…</p>}
    {application && <><p><strong>Status</strong> {statusLabels[application.status]}</p><Decisions application={application} /></>}
    {result && <form key={application?.version ?? 'new'} onSubmit={event => {
      const data = inputData(event)
      void run(async () => {
        await api('clinician/application', 'PUT', { ...data, countyCode: Number(data.countyCode), version: application?.version })
        await load()
        setNotice('Application saved.')
      })
    }}>
      <label>Legal name<input name="legalName" maxLength={160} defaultValue={application?.legalName} required /></label>
      <label>Professional category<select name="category" defaultValue={application?.category} required>
        <option>Doctor</option><option>Nurse</option><option>Physiotherapist</option><option>Caregiver</option><option>Counsellor</option>
      </select></label>
      <label>Licensing regulator<input name="regulator" maxLength={120} defaultValue={application?.regulator} required /></label>
      <label>Registration or license number<input name="licenseNumber" maxLength={100} defaultValue={application?.licenseNumber} required /></label>
      <label htmlFor="application-county">Verification county (Kenya)</label><select id="application-county" name="countyCode" defaultValue={application?.countyCode ?? result.defaultCounty ?? ''} required>
        <option value="" disabled>Choose a county</option>
        {result.counties.map(county => <option key={county.code} value={county.code}>{county.name}</option>)}
      </select>
      <label>Supporting information (optional)<textarea name="supportingInformation" rows={4} maxLength={2000}
        defaultValue={application?.supportingInformation} /></label>
      <button className="button" disabled={busy}>{application ? 'Save application changes' : 'Submit application'}</button>
    </form>}
    {error && <p role="alert">{error}</p>}
  </>
}

function ReviewQueue() {
  const [applications, setApplications] = useState<Application[]>()
  const [counties, setCounties] = useState<County[]>([])
  const [loadError, setLoadError] = useState('')
  const { busy, error, run } = useAction()

  useEffect(() => {
    let active = true
    Promise.all([api<Application[]>('staff/reviews'), api<County[]>('coverage/counties')])
      .then(([rows, countyRows]) => { if (active) { setApplications(rows); setCounties(countyRows) } })
      .catch(failure => { if (active) setLoadError(failure.message) })
    return () => { active = false }
  }, [])

  return <>
    <h1>Clinician review queue</h1>
    {loadError && <p role="alert">{loadError}</p>}
    {error && <p role="alert">{error}</p>}
    {!applications && !loadError && <p role="status">Loading applications…</p>}
    {applications?.length === 0 && <p>No applications yet.</p>}
    {applications?.map(application => (
      <article className="review-card" key={application.id}>
        <h2>{application.legalName}</h2>
        <p>{application.category} · {counties.find(county => county.code === application.countyCode)?.name}</p>
        <p>{application.regulator} · {application.licenseNumber}</p>
        {application.supportingInformation && <p>{application.supportingInformation}</p>}
        <p><strong>{statusLabels[application.status]}</strong></p>
        <Decisions application={application} />
        {application.status === 'Submitted' && <form onSubmit={event => {
          const decision = inputData(event)
          void run(async () => {
            await api('staff/reviews/' + application.id, 'POST', { ...decision,
              virtualPrescribingUntil: decision.virtualPrescribingUntil ? new Date(String(decision.virtualPrescribingUntil)).toISOString() : null,
              depressionCareVerified: decision.depressionCareVerified === 'on', version: application.version })
            setApplications(await api<Application[]>('staff/reviews'))
          })
        }}>
          {application.category === 'Doctor' && <label>Verified virtual prescribing scope valid until (optional, local time)
            <input type="datetime-local" name="virtualPrescribingUntil" />
            <small>Grant only after checking credentials and scope. Document the evidence below. Simulator only.</small>
          </label>}
          {application.category === 'Counsellor' && <>
            <label className="check"><input type="checkbox" name="depressionCareVerified" /> I verified eligibility for depression care. Record evidence below.</label>
            <label>Verified session languages<select name="sessionLanguage"><option value="">Unspecified</option>
              <option>English</option><option>Kiswahili</option><option>Both</option></select></label>
          </>}
          <label>Decision<select name="decision">
            <option value="CorrectionsRequested">Request corrections</option>
            <option value="Approved">Approve</option>
            <option value="Rejected">Reject</option>
          </select></label>
          <label>Reason or manual verification evidence<textarea name="reason" maxLength={2000} required /></label>
          <button className="button" disabled={busy}>Record decision</button>
        </form>}
      </article>
    ))}
  </>
}

export default function AccountPage({ path, session, sessionError }: {
  path: string; session?: Session; sessionError: boolean
}) {

  let content
  if (path === '/register' || path === '/sign-in') content = <AccountForm register={path === '/register'} />
  else if (path === '/private') content = <PrivateUpdate />
  else if (sessionError) content = <p role="alert">Unable to check your session. Reload to try again.</p>
  else if (!session) content = <p role="status">Checking your session…</p>
  else if (!session.signedIn && path === '/visits/request') content =
    <p><a className="button" href={bookingLink('/sign-in')}>Sign in to request an appointment</a></p>
  else if (!session.signedIn) content = <p><a href="/sign-in">Sign in</a> to continue.</p>
  else if (path === '/orders' && session.role === 'Patient') content = <Orders />
  else if (path === '/pickup' && session.role === 'Pharmacy') content = <Orders pharmacy />
  else if (path === '/clinician/application' && session.role === 'Clinician') content = <ClinicianForm />
  else if (path === '/staff/mfa' && session.role === 'Staff' && !session.mfa) content = <Enrollment />
  else if (path === '/staff/phone-bookings' && session.role === 'Staff') content = session.mfa
    ? <PhoneBooking /> : <p><a href="/staff/mfa">Set up staff MFA</a> to assist a caller.</p>
  else if (path === '/staff/payments' && session.role === 'Staff') content = session.mfa
    ? <StaffPayments /> : <p><a href="/staff/mfa">Set up staff MFA</a> to access payment review.</p>
  else if (path === '/staff/disputes' && session.role === 'Staff') content = session.mfa
    ? <DisputeQueue /> : <p><a href="/staff/mfa">Set up staff MFA</a> to access the dispute queue.</p>
  else if (path === '/staff/reviews' && session.role === 'Staff') content = session.mfa
    ? <><p><a className="button" href="/staff/phone-bookings">Assist a caller</a></p><p><a href="/staff/disputes">Visit dispute queue</a> · <a href="/staff/payments">Simulated payment review</a></p><ReviewQueue /></> : <p><a href="/staff/mfa">Set up staff MFA</a> to access the review queue.</p>
  else if (path === '/visits/request' && session.role === 'Patient') content = <RequestVisit />
  else if (path === '/visits/favorites' && session.role === 'Patient') content = <Favorites />
  else if (path === '/visits' && session.role === 'Patient') content = <MyVisits />
  else if (path === '/clinician/offers' && session.role === 'Clinician') content = <ClinicianOffers />
  else if (path === '/account') content = <><h1>Your account</h1>
    {session.role === 'Pharmacy' && <a href="/pickup">Pharmacy pickup</a>}
    {session.role === 'Clinician' && <p><a href="/clinician/application">Clinician application</a> · <a href="/clinician/offers">Availability and offers</a></p>}
    {session.role === 'Staff' && <a href={session.mfa ? '/staff/reviews' : '/staff/mfa'}>{session.mfa ? 'Review queue' : 'Set up MFA'}</a>}
    {session.role === 'Patient' && <p><a href="/visits/request">Request a home visit</a> · <a href="/visits">My visits</a> · <a href="/visits/favorites">Favorite clinicians</a></p>}
    {(session.role === 'Patient' || session.role === 'Clinician') && <ProfileForm />}
    {session.role === 'Patient' && <PhoneLinkPanel />}
  </>
  else content = <><h1>Access restricted</h1><a href="/account">Return to your account</a></>

  return <section className="wrap account-page">
    {content}
  </section>
}

