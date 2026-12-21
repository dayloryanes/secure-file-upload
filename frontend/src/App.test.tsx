// @vitest-environment jsdom
import { cleanup, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, test, vi } from 'vitest'
import App from './App'

vi.mock('./useUploadUpdates', () => ({
  uploadsQueryKey: ['uploads'],
  useUploadUpdates: () => undefined,
}))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

test('signs in through the form, restores the account after refresh, and signs out', async () => {
  const user = userEvent.setup()
  const email = 'admin@example.test'
  let signedIn = false
  vi.stubGlobal('fetch', vi.fn(async (path: string, options?: RequestInit) => {
    if (path === '/api/auth/session') {
      return signedIn
        ? Response.json({ email, role: 'Admin' })
        : new Response(null, { status: 401 })
    }

    if (path === '/api/uploads') return Response.json([])

    if (path === '/api/auth/csrf') return Response.json({ token: signedIn ? 'in' : 'out' })

    if (path === '/api/auth/login') {
      expect(options?.method).toBe('POST')
      expect(new Headers(options?.headers).get('X-CSRF-Token')).toBe('out')
      expect(JSON.parse(String(options?.body))).toEqual({ email, password: 'DemoAdmin!2026' })
      signedIn = true
      return new Response(null, { status: 204 })
    }

    expect(path).toBe('/api/auth/logout')
    expect(options?.method).toBe('POST')
    expect(new Headers(options?.headers).get('X-CSRF-Token')).toBe('in')
    signedIn = false
    return new Response(null, { status: 204 })
  }))

  const page = render(<App />)
  await screen.findByRole('heading', { name: 'Sign in' })
  await user.type(screen.getByLabelText('Email'), email)
  await user.type(screen.getByLabelText('Password'), 'DemoAdmin!2026')
  await user.click(screen.getByRole('button', { name: 'Sign in' }))
  await screen.findByText(email)
  expect(screen.getByText('Admin')).toBeTruthy()

  page.unmount()
  render(<App />)
  await screen.findByText(email)
  await user.click(screen.getByRole('button', { name: 'Sign out' }))
  await screen.findByRole('heading', { name: 'Sign in' })
  expect(screen.queryByText(email)).toBeNull()
})

test('shows a validation message when the API denies sign-in', async () => {
  const user = userEvent.setup()
  vi.stubGlobal('fetch', vi.fn(async (path: string) => path === '/api/auth/csrf'
    ? Response.json({ token: 'out' })
    : new Response(null, { status: 401 })))

  render(<App />)
  await screen.findByRole('heading', { name: 'Sign in' })
  await user.type(screen.getByLabelText('Email'), 'user@example.test')
  await user.type(screen.getByLabelText('Password'), 'incorrect')
  await user.click(screen.getByRole('button', { name: 'Sign in' }))
  expect((await screen.findByRole('alert')).textContent).toBe('Unable to sign in with these credentials.')
})
