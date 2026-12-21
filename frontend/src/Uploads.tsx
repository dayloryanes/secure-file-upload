import { QueryClient, QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { FormEvent, PropsWithChildren } from 'react'
import { sendWithCsrf } from './api'
import { uploadsQueryKey, useUploadUpdates } from './useUploadUpdates'

type UploadStatus = 'Pending' | 'Inspecting' | 'Approved' | 'Rejected' | 'InspectionFailed'

type Upload = {
  id: string
  ownerId: string
  name: string
  status: UploadStatus
  canDownload: boolean
}

const statusLabels: Record<UploadStatus, string> = {
  Pending: 'Pending',
  Inspecting: 'Inspecting',
  Approved: 'Approved',
  Rejected: 'Rejected',
  InspectionFailed: 'Inspection failed',
}

type UploadWorkspaceProps = PropsWithChildren<{ admin: boolean }>

export function Uploads({ admin, children }: UploadWorkspaceProps) {
  const [queryClient] = useState(() => new QueryClient())

  return (
    <QueryClientProvider client={queryClient}>
      <UploadWorkspace admin={admin}>{children}</UploadWorkspace>
    </QueryClientProvider>
  )
}

function UploadWorkspace({ admin, children }: UploadWorkspaceProps) {
  const queryClient = useQueryClient()
  const [submitting, setSubmitting] = useState(false)
  const [message, setMessage] = useState('')
  const [uploadError, setUploadError] = useState('')
  const query = useQuery({
    queryKey: uploadsQueryKey,
    queryFn: async ({ signal }): Promise<Upload[]> => {
      const response = await fetch('/api/uploads', { signal })
      if (!response.ok) throw new Error('Unable to load uploads.')
      return response.json()
    },
    retry: false,
  })
  const uploads = query.isError ? undefined : query.data

  useUploadUpdates()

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
        void queryClient.invalidateQueries({ queryKey: uploadsQueryKey })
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
      {children}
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
      <section className="panel uploads-list" aria-labelledby="uploads-heading">
        <h2 id="uploads-heading">{admin ? 'All uploads' : 'Your uploads'}</h2>
        {query.isError && (
          <>
            <p role="alert">Unable to load uploads.</p>
            <button type="button" onClick={() => void query.refetch()}>Retry</button>
          </>
        )}
        {query.isPending && <p role="status">Loading uploads…</p>}
        {uploads?.length === 0 && <p>No uploads yet.</p>}
        {uploads && uploads.length > 0 && (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Upload records">
            <table>
              <thead>
                <tr>
                  <th scope="col">File</th>
                  <th scope="col">Status</th>
                  {admin && <th scope="col">Owner ID</th>}
                  <th scope="col">Original</th>
                </tr>
              </thead>
              <tbody>
                {uploads.map((record) => (
                  <tr key={record.id}>
                    <td>{record.name}</td>
                    <td>
                      <span className="upload-status" data-status={record.status}>{statusLabels[record.status]}</span>
                    </td>
                    {admin && <td>{record.ownerId}</td>}
                    <td>
                      {record.canDownload && (
                        <a href={`/api/uploads/${record.id}/download`} aria-label={`Download ${record.name}`}>Download</a>
                      )}
                      {admin && record.status === 'Approved' && !record.canDownload && (
                        <span className="download-note">Owner only</span>
                      )}
                    </td>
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
