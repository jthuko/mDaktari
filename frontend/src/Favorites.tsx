import { api, useAction, useResource } from './account-api'

export type FavoriteClinician = { id: string; name: string; profession: string | null; isApproved: boolean }

export function FavoriteToggle({ clinician, saved, onChange }: {
  clinician: { id: string; name: string }
  saved: boolean
  onChange: (saved: boolean) => void
}) {
  const { error, busy, run } = useAction()
  return <div>
    <button type="button" className="text-button" disabled={busy}
      aria-label={(saved ? 'Remove ' : 'Save ') + clinician.name + (saved ? ' from favorites' : ' to favorites')}
      onClick={() => void run(async () => {
        await api('visits/favorites/' + encodeURIComponent(clinician.id), saved ? 'DELETE' : 'PUT')
        onChange(!saved)
      })}>
      {saved ? 'Remove favorite' : 'Save favorite'}
    </button>
    {error && <p role="alert">{error}</p>}
  </div>
}

export default function Favorites() {
  const { data, error, setData } = useResource<FavoriteClinician[]>('visits/favorites')

  return <>
    <h1>Favorite clinicians</h1>
    <p><a href="/visits">My visits</a></p>
    {error && <p role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading favorite clinicians…</p>}
    {data?.length === 0 && <p>Save clinicians from your past visits or when choosing a clinician for a new visit.</p>}
    {data?.map(clinician => <article className="review-card" key={clinician.id}>
      <h2>{clinician.name}</h2>
      {clinician.profession && <p>{clinician.profession}</p>}
      <p>{clinician.isApproved ? 'Check availability for your visit location and time.' : 'Currently unavailable for new visits.'}</p>
      <div className="hero-actions">
        <a className="button" href={'/visits/request?clinician=' + encodeURIComponent(clinician.id)}
          aria-label={'Request a visit with ' + clinician.name}>Request a visit</a>
        <FavoriteToggle clinician={clinician} saved={true}
          onChange={() => setData(rows => rows?.filter(row => row.id !== clinician.id))} />
      </div>
    </article>)}
  </>
}
