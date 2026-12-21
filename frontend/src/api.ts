export type Account = {
  email: string
  role: 'User' | 'Admin'
}

export type DemoCredential = Account & { password: string }

export async function readDemoAccounts(signal: AbortSignal): Promise<DemoCredential[]> {
  const response = await fetch('/api/auth/demo-accounts', { signal })
  if (!response.ok) return []
  return response.json()
}

export async function readSession(signal?: AbortSignal): Promise<Account | null> {
  const response = await fetch('/api/auth/session', { signal })
  if (response.status === 401) return null
  if (!response.ok) throw new Error('Unable to check your session.')
  return response.json()
}

export async function sendWithCsrf(path: string, options: RequestInit): Promise<Response> {
  const response = await fetch('/api/auth/csrf')
  if (!response.ok) throw new Error('Unable to start a secure request.')
  const { token }: { token: string } = await response.json()
  const headers = new Headers(options.headers)
  headers.set('X-CSRF-Token', token)
  return fetch(path, { ...options, headers })
}
