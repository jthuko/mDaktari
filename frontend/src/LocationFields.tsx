import { useEffect, useState } from 'react'

export type County = { code: number; name: string }
export type ServiceArea = { countryCode: string; countyCode: number }
export type Profile = ServiceArea & { displayName?: string; phoneNumber?: string }
export type ProfileResponse = { email: string; profile: Profile | null }

export default function LocationFields({ initial, label = 'County', onChange, onLocationChange }: {
  initial?: Profile | null; label?: string; onChange?: () => void; onLocationChange?: (area: ServiceArea | null) => void
}) {
  const [country, setCountry] = useState(initial?.countryCode ?? '')
  const [counties, setCounties] = useState<County[]>()
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    if (country !== 'KE') return
    let active = true
    fetch('/api/coverage/counties').then(response => {
      if (!response.ok) throw new Error('County lookup failed.')
      return response.json()
    }).then((data: County[]) => {
      if (active) setCounties(data.sort((first, second) => first.name.localeCompare(second.name, 'en-KE')))
    })
      .catch(() => { if (active) setFailed(true) })
    return () => { active = false }
  }, [country])

  return <>
    <label>Country<select name="countryCode" value={country} required onChange={event => {
      setCountry(event.target.value)
      onLocationChange?.(null)
      onChange?.()
    }}>
      <option value="" disabled>Choose a country</option>
      <option value="KE">Kenya</option>
    </select></label>
    {country === 'KE' && <>
      {failed && <p role="alert">Counties could not be loaded. Reload to try again.</p>}
      <label>{label}<select name="countyCode" defaultValue={counties ? initial?.countyCode ?? '' : ''}
        key={counties ? 'loaded' : 'loading'} required onChange={event => {
          const countyCode = Number(event.target.value)
          onLocationChange?.(countyCode ? { countryCode: country, countyCode } : null)
          onChange?.()
        }}>
        <option value="" disabled>{counties ? 'Choose a county' : 'Loading counties…'}</option>
        {counties?.map(county => <option key={county.code} value={county.code}>{county.name}</option>)}
      </select></label>
    </>}
  </>
}

