import { useState } from 'react'
import { api, inputData, useAction, useResource } from './account-api'

const path = 'account/phone-link'
type Link = { number: string | null }

export default function PhoneLinkPanel() {
  const { data, setData, error: loadError } = useResource<Link>(path)
  const { busy, error, run } = useAction()
  const [challenge, setChallenge] = useState<{ id: string }>()
  const [changing, setChanging] = useState(false)
  const [unlinking, setUnlinking] = useState(false)
  const [notice, setNotice] = useState('')

  return <section className="review-card" aria-labelledby="phone-link-heading">
    <h2 id="phone-link-heading">Link a phone number for text booking</h2>
    <p>New SMS and WhatsApp requests from your verified number will appear in My visits.</p>
    {loadError && <p role="alert">{loadError}</p>}
    {!data && !loadError && <p role="status">Loading your phone link…</p>}
    {data?.number && <p>Verified number <strong>{data.number}</strong></p>}
    {notice && <p role="status">{notice}</p>}
    {data && !unlinking && !challenge && (!data.number || changing) && <form onSubmit={event => {
      const draft = inputData(event)
      void run(async () => {
        setChallenge(await api<{ id: string }>(path + '/start', 'POST', draft))
        setNotice('Verification code sent by SMS. The code expires in five minutes.')
      })
    }}>
      <label>Phone country code<select name="callingCode" defaultValue="254">
        <option value="254">Kenya (+254)</option>
        <option value="256">Uganda (+256)</option>
        <option value="255">Tanzania (+255)</option>
        <option value="44">United Kingdom (+44)</option>
        <option value="1">United States or Canada (+1)</option>
      </select></label>
      <label>Phone number to verify<input name="number" type="tel" autoComplete="tel-national" maxLength={40} required /></label>
      {data.number && <label>Current password<input name="password" type="password" autoComplete="current-password" maxLength={128} required /></label>}
      <button className="button" disabled={busy}>Send verification code</button>
    </form>}
    {challenge && <form onSubmit={event => {
      const { code } = inputData(event)
      void run(async () => {
        setData(await api<Link>(path + '/verify', 'POST', { id: challenge.id, code }))
        setChallenge(undefined)
        setChanging(false)
        setNotice('Phone number verified.')
      })
    }}>
      <label>SMS verification code<input name="code" inputMode="numeric" autoComplete="one-time-code" pattern="[0-9]{6}" maxLength={6} required /></label>
      <div className="hero-actions">
        <button className="button" disabled={busy}>Verify number</button>
        <button type="button" className="text-button" disabled={busy}
          onClick={() => { setChallenge(undefined); setNotice('') }}>Request another code</button>
      </div>
    </form>}
    {data?.number && !challenge && !changing && !unlinking && <div className="hero-actions">
      <button className="text-button" onClick={() => { setChanging(true); setNotice('') }}>Change number</button>
      <button className="text-button" onClick={() => { setUnlinking(true); setNotice('') }}>Unlink number</button>
    </div>}
    {unlinking && <form onSubmit={event => {
      const { password } = inputData(event)
      void run(async () => {
        await api(path + '/unlink', 'POST', { password })
        setData({ number: null })
        setUnlinking(false)
        setNotice('Phone number unlinked.')
      })
    }}>
      <label>Current password<input name="password" type="password" autoComplete="current-password" maxLength={128} required /></label>
      <div className="hero-actions">
        <button className="button" disabled={busy}>Confirm unlink</button>
        <button className="text-button" type="button" disabled={busy} onClick={() => setUnlinking(false)}>Cancel</button>
      </div>
    </form>}
    {error && <p role="alert">{error}</p>}
  </section>
}
