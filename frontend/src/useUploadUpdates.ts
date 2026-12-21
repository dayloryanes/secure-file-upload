import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'

export const uploadsQueryKey = ['uploads'] as const

export function useUploadUpdates() {
  const queryClient = useQueryClient()

  useEffect(() => {
    const connection = new HubConnectionBuilder()
      .withUrl('/api/uploads/status')
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()
    let disposed = false
    let retry: ReturnType<typeof setTimeout> | undefined

    async function refresh() {
      await queryClient.cancelQueries({ queryKey: uploadsQueryKey })
      if (!disposed) await queryClient.invalidateQueries({ queryKey: uploadsQueryKey })
    }

    function scheduleRetry() {
      if (!disposed) retry = setTimeout(() => void start(), 2500)
    }

    async function start() {
      try {
        await connection.start()
        if (!disposed) await refresh()
      } catch {
        scheduleRetry()
      }
    }

    connection.on('UploadsChanged', refresh)
    connection.onreconnected(refresh)
    connection.onclose(scheduleRetry)
    retry = setTimeout(() => void start(), 0)

    return () => {
      disposed = true
      clearTimeout(retry)
      void connection.stop()
    }
  }, [queryClient])
}
