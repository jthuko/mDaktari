export type BookingServices = { telemedicine: boolean; counselling: boolean; caregiver: boolean }

export const virtualLinks = {
  telemedicine: '/visits/request?profession=Doctor&virtual=true',
  counselling: '/visits/request?profession=Counselling&virtual=true',
}

// Carry only known booking choices across authentication, never a redirect URL.
export function bookingLink(path: '/sign-in' | '/register' | '/visits/request') {
  const current = new URLSearchParams(location.search)
  const query = new URLSearchParams()
  if (path !== '/visits/request') query.set('next', 'request')
  const profession = current.get('profession')
  if (profession && ['Doctor', 'Nurse', 'Physiotherapist', 'Caregiver', 'Elderly care', 'Counselling'].includes(profession))
    query.set('profession', profession)
  if (profession === 'Counselling' || (profession === 'Doctor' && current.get('virtual') === 'true'))
    query.set('virtual', 'true')
  return query.size ? path + '?' + query : path
}
