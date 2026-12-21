import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { sendWithCsrf } from './api'

type Upload = {
  id: string
  ownerId: string
  name: string
  status: string
}

export function Uploads({ admin }: { admin: boolean }) {
  const [uploads, setUploads] = useState<Upload[] | null>(null)
  const [listError, setListError] = useState(false)
  const [revision, setRevision] = useState(0)
  const [submitting, setSubmitting] = useState(false)
  const [message, setMessage] = useState('')
  const [uploadError, setUploadError] = useState('')

  function refresh() {
    setListError(false)
    setRevision((previous) => previous + 1)
  }

  useEffect(() => {
    const controller = new AbortController()
    async function load() {
      try {
        const response = await fetch('/api/uploads', { signal: controller.signal })
        if (!response.ok) throw new Error()
        const records: Upload[] = await response.json()
        if (!controller.signal.aborted) setUploads(records)
      } catch {
        if (!controller.signal.aborted) setListError(true)
      }
    }

    void load()
    return () => controller.abort()
  }, [revision])

  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const body = new FormData(form)
    setSubmitting(true)
    setMessage('')
    setUploadError('')

    try {
      const response = await sendWithCsrf('/api/uploads', { method: 'POST', body })
      if (response.ok) {
        form.reset()
        setMessage('PDF accepted for inspection.')
        refresh()
      } else if (response.status === 400 || response.status === 413) {
        const problem: { title?: string } = await response.json()
        setUploadError(problem.title ?? 'The PDF could not be accepted.')
      } else {
        throw new Error()
      }
    } catch {
      setUploadError('Unable to upload the PDF. Try again.')
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <div className="upload-area">
      <section className="panel" aria-labelledby="upload-heading">
        <h2 id="upload-heading">Upload a PDF</h2>
        <form onSubmit={upload}>
          <label htmlFor="file">PDF file</label>
          <input id="file" name="file" type="file" accept=".pdf,application/pdf" required />
          <button type="submit" disabled={submitting}>{submitting ? 'Uploading…' : 'Upload PDF'}</button>
        </form>
        {message && <p role="status">{message}</p>}
        {uploadError && <p className="error" role="alert">{uploadError}</p>}
      </section>
      <section className="panel" aria-labelledby="uploads-heading">
        <h2 id="uploads-heading">{admin ? 'All uploads' : 'Your uploads'}</h2>
        {listError && (
          <>
            <p role="alert">Unable to load uploads.</p>
            <button type="button" onClick={refresh}>Retry</button>
          </>
        )}
        {!uploads && !listError && <p role="status">Loading uploads…</p>}
        {uploads?.length === 0 && <p>No uploads yet.</p>}
        {uploads && uploads.length > 0 && (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Upload records">
            <table>
              <thead>
                <tr>
                  <th scope="col">File</th>
                  <th scope="col">Status</th>
                  {admin && <th scope="col">Owner ID</th>}
                </tr>
              </thead>
              <tbody>
                {uploads.map((record) => (
                  <tr key={record.id}>
                    <td>{record.name}</td>
                    <td>{record.status}</td>
                    {admin && <td>{record.ownerId}</td>}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  )
}
