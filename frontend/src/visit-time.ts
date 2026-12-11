export function localTime(value: string, timeZone: string) {
  return new Intl.DateTimeFormat('en-KE', {
    year: 'numeric', month: 'short', day: 'numeric',
    hour: 'numeric', minute: '2-digit', hour12: true, timeZoneName: 'long', timeZone,
  }).format(new Date(value))
}
