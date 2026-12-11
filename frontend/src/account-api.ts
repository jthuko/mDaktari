import { useEffect, useState, type FormEvent } from 'react'

export function useResource<T>(path: string) {
  const [data, setData] = useState<T>()
  const [error, setError] = useState('')
  useEffect(() => {
    let active = true
    api<T>(path).then(value => { if (active) setData(value) })
      .catch(failure => { if (active) setError(failure.message) })
    return () => { active = false }
  }, [path])
  return { data, setData, error }
}

export async function api<T = void>(path: string, method = 'GET', body?: unknown): Promise<T> {
  const headers = new Headers()
  if (method !== 'GET') {
    const response = await fetch('/api/account/csrf', { cache: 'no-store' })
    if (!response.ok) throw new Error('Unable to start the request. Try again.')
    headers.set('X-CSRF-Token', (await response.json()).token)
    if (body !== undefined) headers.set('Content-Type', 'application/json')
  }
  const response = await fetch('/api/' + path, {
    method, headers, cache: 'no-store', body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!response.ok) {
    const detail = response.headers.get('Content-Type')?.includes('json') ? await response.json() : null
    throw new Error(detail?.error ?? ({
      401: 'Sign-in failed or expired. Check your details and try again.',
      403: 'Your session does not have permission for this action.',
      409: 'The record changed. Reload the page and try again.',
    } as Record<number, string>)[response.status] ?? 'The request could not be completed.')
  }
  return response.headers.get('Content-Type')?.includes('json') ? response.json() : undefined as T
}

export function useAction() {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function run(action: () => Promise<void>) {
    setError('')
    setBusy(true)
    try { await action() }
    catch (error) { setError(error instanceof Error ? error.message : 'Try again.') }
    finally { setBusy(false) }
  }

  return { error, busy, run }
}

export function inputData(event: FormEvent<HTMLFormElement>) {
  event.preventDefault()
  return Object.fromEntries(new FormData(event.currentTarget))
}
