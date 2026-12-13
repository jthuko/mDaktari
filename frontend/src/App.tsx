import { useEffect, useState } from 'react'
import { api, useAction } from './account-api'
import './App.css'
import AccountPage, { type Session } from './AccountPage'
import { CountrySelection, KenyaCoverage } from './Coverage'

const visitSteps = [
  ['Select a visit', 'Choose the type of care you need and a preferred appointment time.'],
  ['Choose a clinician', 'Select a clinician or ask mDaktari to match you with an eligible clinician.'],
  ['Receive care at home', 'After the appointment is confirmed, your clinician comes to your home.'],
]

function Landing() {
  return (
    <>
      <section className="hero">
        <div className="wrap hero-grid">
          <div>
            <h1>Healthcare that comes to your home.</h1>
            <p className="intro">mDaktari is building a simpler way to arrange home visits from doctors, nurses, and physiotherapists across Africa, starting in Kenya.</p>
            <div className="hero-actions">
              <a className="button" href="/visits/request?profession=Counselling">Virtual Counselling</a>
              <a className="button" href="/visits/request">Request a home visit <span aria-hidden="true">→</span></a>
              <a href="/register?role=clinician">Apply as a clinician</a>
            </div>
          </div>
          <aside className="care-panel" aria-labelledby="care-types">
            <h2 id="care-types">Who can visit</h2>
            <ul>
              <li>Doctors</li>
              <li>Nurses</li>
              <li>Physiotherapists</li>
            </ul>
          </aside>
        </div>
      </section>

      <section className="wrap steps" aria-labelledby="how-it-works">
        <h2 id="how-it-works">How home visits will work</h2>
        <ol>
          {visitSteps.map(([title, description]) => (
            <li key={title}><h3>{title}</h3><p>{description}</p></li>
          ))}
        </ol>
      </section>

      <section className="wrap launch" aria-labelledby="launch-status">
        <h2 id="launch-status">What’s available now</h2>
        <p>You can request a home visit online when a verified clinician serves your county and has an opening. WhatsApp, SMS and assisted phone booking are planned.</p>
      </section>
    </>
  )
}

export default function App() {
  const path = window.location.pathname.replace(/\/$/, '')
  const [session, setSession] = useState<Session>()
  const [sessionError, setSessionError] = useState(false)
  const { busy, error, run } = useAction()

  useEffect(() => {
    let active = true
    api<Session>('account/session').then(value => { if (active) setSession(value) })
      .catch(() => { if (active) setSessionError(true) })
    return () => { active = false }
  }, [])

  const coverage = path === '/coverage'
  const kenya = path === '/coverage/kenya'
  const accountPage = ['/private', '/orders', '/pickup', '/register', '/sign-in', '/account', '/clinician/application', '/staff/mfa', '/staff/reviews', '/staff/disputes', '/staff/payments', '/staff/phone-bookings', '/visits', '/visits/request', '/visits/favorites', '/clinician/offers'].includes(path)

  useEffect(() => {
    document.title = accountPage ? 'Accounts | mDaktari' : kenya ? 'Kenya coverage | mDaktari' : coverage ? 'Choose your country | mDaktari' : 'mDaktari | Healthcare that comes to your home'
  }, [coverage, kenya, accountPage])

  useEffect(() => {
    if (path === '' && location.hash === '#how-it-works') {
      const frame = requestAnimationFrame(() => document.getElementById('how-it-works')?.scrollIntoView())
      return () => cancelAnimationFrame(frame)
    }
  }, [path])

  return (
    <>
      <a className="skip-link" href="#main">Skip to content</a>
      <header className="site-header">
        <div className="wrap header-inner">
          <a className="wordmark" href="/">mDaktari</a>
          <nav aria-label="Main navigation">
            <a href="/#how-it-works">How it works</a>
            <a href="/account">Account</a>
            <a href="/coverage" aria-current={coverage ? 'page' : kenya ? 'location' : undefined}>Coverage</a>
            {session?.signedIn ? <button type="button" className="header-session" disabled={busy}
              onClick={() => void run(async () => { await api('account/logout', 'POST'); location.assign('/') })}>Sign out</button>
              : session && <a href={path === '/visits/request' ? '/sign-in?next=request' : '/sign-in'}>Sign in</a>}
          </nav>
        </div>
        {error && <p className="wrap" role="alert">{error}</p>}
      </header>
      <main id="main">
        {coverage ? <CountrySelection /> : kenya ? <KenyaCoverage /> : accountPage ? <AccountPage path={path} session={session} sessionError={sessionError} /> : path === '' ? <Landing /> : (
          <section className="wrap directory">
            <h1>Page unavailable</h1>
            <a href="/">Return to mDaktari</a>
          </section>
        )}
      </main>
      <footer className="site-footer">
        <div className="wrap"><a href="/">mDaktari</a><a href="/coverage">Coverage</a></div>
      </footer>
    </>
  )
}

