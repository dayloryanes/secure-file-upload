import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { readDemoAccounts, readSession, sendWithCsrf } from './api'
import type { Account, DemoCredential } from './api'
import { Uploads } from './Uploads'
import './App.css'

function DemoAccountReference() {
  const [accounts, setAccounts] = useState<DemoCredential[]>([])

  useEffect(() => {
    const controller = new AbortController()
    readDemoAccounts(controller.signal)
      .then((credentials) => {
        if (!controller.signal.aborted) setAccounts(credentials)
      })
      .catch(() => {
        // The sign-in form remains usable if the optional reference is unavailable.
      })
    return () => controller.abort()
  }, [])

  if (accounts.length === 0) return null

  return (
    <section className="demo-accounts" aria-labelledby="demo-accounts-heading">
      <h2 id="demo-accounts-heading">Demo accounts</h2>
      {accounts.map(({ email, password, role }) => (
        <div key={email}>
          <h3>{role}</h3>
          <dl>
            <dt>Email</dt>
            <dd><code>{email}</code></dd>
            <dt>Password</dt>
            <dd><code>{password}</code></dd>
          </dl>
        </div>
      ))}
    </section>
  )
}

function App() {
  const [account, setAccount] = useState<Account | null>(null)
  const [loading, setLoading] = useState(true)
  const [sessionError, setSessionError] = useState(false)
  const [sessionAttempt, setSessionAttempt] = useState(0)
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    const controller = new AbortController()
    readSession(controller.signal)
      .then((session) => {
        if (!controller.signal.aborted) setAccount(session)
      })
      .catch(() => {
        if (!controller.signal.aborted) setSessionError(true)
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false)
      })
    return () => controller.abort()
  }, [sessionAttempt])

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setSubmitting(true)
    setError('')

    try {
      const response = await sendWithCsrf('/api/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: form.get('email'), password: form.get('password') }),
      })

      if (response.status === 401) {
        setError('Unable to sign in with these credentials.')
        return
      }

      if (!response.ok) throw new Error()
      const session = await readSession()
      if (!session) throw new Error()
      setAccount(session)
    } catch {
      setError('Unable to complete sign-in. Try again.')
    } finally {
      setSubmitting(false)
    }
  }

  async function signOut() {
    setSubmitting(true)
    setError('')
    try {
      const response = await sendWithCsrf('/api/auth/logout', { method: 'POST' })
      if (!response.ok && response.status !== 401) throw new Error()
      setAccount(null)
    } catch {
      setError('Unable to sign out. Try again.')
    } finally {
      setSubmitting(false)
    }
  }

  function retrySession() {
    setSessionError(false)
    setLoading(true)
    setSessionAttempt((attempt) => attempt + 1)
  }

  const accountPanel = (
    <section className="panel" aria-labelledby={loading ? undefined : 'account-heading'}>
      {loading ? (
        <p role="status">Checking your session…</p>
      ) : sessionError ? (
        <>
          <h1 id="account-heading">Session unavailable</h1>
          <p role="alert">Unable to check your session.</p>
          <button type="button" onClick={retrySession}>Try again</button>
        </>
      ) : account ? (
        <>
          <h1 id="account-heading">Your account</h1>
          <dl>
            <dt>Email</dt>
            <dd>{account.email}</dd>
            <dt>Role</dt>
            <dd>{account.role}</dd>
          </dl>
          <button type="button" disabled={submitting} onClick={signOut}>Sign out</button>
          {error && <p className="error" role="alert">{error}</p>}
        </>
      ) : (
        <>
          <h1 id="account-heading">Sign in</h1>
          <form onSubmit={signIn}>
            <label htmlFor="email">Email</label>
            <input id="email" name="email" type="email" autoComplete="username" required />
            <label htmlFor="password">Password</label>
            <input id="password" name="password" type="password" autoComplete="current-password" required />
            <button type="submit" disabled={submitting}>{submitting ? 'Signing in…' : 'Sign in'}</button>
          </form>
          {error && <p className="error" role="alert">{error}</p>}
          <DemoAccountReference />
        </>
      )}
    </section>
  )

  return (
    <main className="shell">
      <header className="brand">SecureFileUpload</header>
      {account ? <Uploads admin={account.role === 'Admin'}>{accountPanel}</Uploads> : accountPanel}
    </main>
  )
}

export default App
