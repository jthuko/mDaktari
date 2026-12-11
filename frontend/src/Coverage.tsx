import { useEffect, useState } from 'react'

type County = { code: number; name: string }

export function CountrySelection() {
  return (
    <section className="wrap directory" aria-labelledby="country-heading">
      <h1 id="country-heading">Choose your country</h1>
      <p>mDaktari is starting in Kenya and plans to expand to more African countries.</p>
      <a className="country-link" href="/coverage/kenya">
        <span>Kenya</span><span aria-hidden="true">→</span>
      </a>
    </section>
  )
}

export function KenyaCoverage() {
  const [counties, setCounties] = useState<County[]>([])
  const [status, setStatus] = useState<'loading' | 'ready' | 'error'>('loading')
  const [attempt, setAttempt] = useState(0)
  const [query, setQuery] = useState('')
  const search = query.trim().toLowerCase()
  const matches = counties.filter(county => county.name.toLowerCase().includes(search))

  useEffect(() => {
    const controller = new AbortController()
    fetch('/api/coverage/counties', { signal: controller.signal })
      .then(response => {
        if (!response.ok) throw new Error('Coverage request failed')
        return response.json() as Promise<County[]>
      })
      .then(data => {
        setCounties(data)
        setStatus('ready')
      })
      .catch(() => {
        if (!controller.signal.aborted) setStatus('error')
      })
    return () => controller.abort()
  }, [attempt])

  return (
    <section className="wrap directory" aria-labelledby="kenya-heading">
      <a className="back-link" href="/coverage">Back to country selection</a>
      <h1 id="kenya-heading">Kenya coverage</h1>
      <section className="booking-status" aria-labelledby="booking-heading">
        <h2 id="booking-heading">Home visit booking</h2>
        <p>Use the visit request form to check clinician availability for your county and preferred time.</p>
      </section>
      <p><a href="/visits/request">Request a home visit</a></p>
      <section aria-labelledby="counties">
        <h2 id="counties">County directory</h2>
        <label className="county-search" htmlFor="county-query">Find your county
          <input id="county-query" type="search" value={query} onChange={event => setQuery(event.target.value)} />
        </label>
        <div role="status">
          {status === 'loading' && <p>Loading counties…</p>}
          {status === 'error' && <p>{navigator.onLine ? 'The county directory is unavailable.' : 'You are offline.'}</p>}
          {status === 'ready' && (counties.length === 0 ? <p>No counties are listed.</p>
            : matches.length === 0 ? <p>No counties match your search.</p>
            : <p>{search ? matches.length + ' of ' + counties.length + ' counties' : counties.length + ' counties'}</p>)}
        </div>
        {status === 'error' && <button className="button" onClick={() => {
          setStatus('loading')
          setAttempt(previous => previous + 1)
        }}>Try again</button>}
        {status === 'ready' && matches.length > 0 && (
          <ul>{matches.map(county => <li key={county.code}>{county.name}</li>)}</ul>
        )}
      </section>
    </section>
  )
}
