import { useQueryClient } from '@tanstack/react-query'
import { Clock } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { authApi } from '@/api/auth'
import { invalidateAntiforgeryToken } from '@/api/client'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog'
import { SESSION_QUERY_KEY, useSession } from '@/hooks/useSession'
import { notify } from '@/hooks/useToast'
import { useI18n } from '@/i18n/useI18n'

/** Shared between tabs, so working in one keeps the others from warning. */
const ACTIVITY_KEY = 'openportal-activity'

const MINUTE = 60_000

/** The server records activity at most once a minute. */
const PING_INTERVAL = MINUTE
const WARNING_AHEAD = 2 * MINUTE
const SESSION_CHECK_INTERVAL = 5_000

const ACTIVITY_EVENTS = ['pointerdown', 'keydown', 'wheel', 'touchstart'] as const

function readShared(): number {
  try {
    return Number(window.localStorage.getItem(ACTIVITY_KEY)) || 0
  } catch {
    return 0
  }
}

function writeShared(value: number) {
  try {
    window.localStorage.setItem(ACTIVITY_KEY, String(value))
  } catch {
    // Private mode or blocked storage: each tab keeps its own clock.
  }
}

/**
 * Warns before the portal's idle timeout ends the session (Settings → Security). Using the page (a click, a key)
 * tells the server the person is still there, at most once a minute; the notification bell's own polling does not.
 * Two minutes before the end a dialog counts down, with a way to stay signed in.
 */
export function IdleWarning() {
  const { t } = useI18n()
  const { session } = useSession()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const idleMinutes = session.isAuthenticated ? session.features.idleTimeoutMinutes : 0
  const lastPing = useRef(Date.now())
  const warning = useRef(false)
  const [remaining, setRemaining] = useState<number | null>(null)

  useEffect(() => {
    if (idleMinutes <= 0) {
      return
    }

    lastPing.current = Math.max(Date.now(), readShared())
    const controller = new AbortController()
    let checking = false
    let nextCheckAt = 0

    const ping = (force: boolean) => {
      const now = Date.now()
      if (!force && now - Math.max(lastPing.current, readShared()) < PING_INTERVAL) {
        return
      }

      lastPing.current = now
      writeShared(now)
      void authApi.session().catch(() => undefined)
    }

    const onActivity = () => {
      // While the warning shows, only its button counts: a stray key press must not hide it unread.
      if (!warning.current) ping(false)
    }

    const onStorage = (event: StorageEvent) => {
      if (event.key === ACTIVITY_KEY) {
        lastPing.current = Math.max(lastPing.current, Number(event.newValue) || 0)
      }
    }

    const checkSession = async () => {
      checking = true
      try {
        const current = await authApi.checkSession(controller.signal)
        if (controller.signal.aborted || current.isAuthenticated) return

        window.clearInterval(tick)
        warning.current = false
        setRemaining(null)
        invalidateAntiforgeryToken()
        queryClient.clear()
        queryClient.setQueryData(SESSION_QUERY_KEY, current)
        notify.info(t('idle.signedOut'))
        void navigate('/sign-in', { replace: true })
      } catch {
        // A temporary request failure leaves the countdown in its checking state until the next probe.
      } finally {
        checking = false
      }
    }

    const tick = window.setInterval(() => {
      const now = Date.now()
      const deadline = Math.max(lastPing.current, readShared()) + idleMinutes * MINUTE
      const left = deadline - now

      if (left <= 0) {
        warning.current = true
        setRemaining(0)
        if (!checking && now >= nextCheckAt) {
          nextCheckAt = now + SESSION_CHECK_INTERVAL
          void checkSession()
        }
        return
      }

      warning.current = left <= WARNING_AHEAD
      setRemaining(warning.current ? left : null)
    }, 1000)

    for (const name of ACTIVITY_EVENTS) window.addEventListener(name, onActivity, { passive: true })
    window.addEventListener('storage', onStorage)

    return () => {
      controller.abort()
      window.clearInterval(tick)
      for (const name of ACTIVITY_EVENTS) window.removeEventListener(name, onActivity)
      window.removeEventListener('storage', onStorage)
    }
  }, [idleMinutes, navigate, queryClient, t])

  function stay() {
    const now = Date.now()
    lastPing.current = now
    writeShared(now)
    warning.current = false
    setRemaining(null)
    void authApi.session().catch(() => undefined)
  }

  async function signOut() {
    warning.current = false
    setRemaining(null)
    try {
      await authApi.logout()
    } finally {
      queryClient.clear()
      await navigate('/sign-in', { replace: true })
    }
  }

  const seconds = remaining === null ? 0 : Math.ceil(remaining / 1000)
  const clock = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`

  return (
    <AlertDialog open={remaining !== null}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle className="flex items-center gap-2">
            <Clock className="size-5" />
            {t('idle.title')}
          </AlertDialogTitle>
          <AlertDialogDescription>{remaining === 0 ? t('idle.checking') : t('idle.description', { time: clock })}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel onClick={() => void signOut()}>{t('nav.signOut')}</AlertDialogCancel>
          <AlertDialogAction onClick={stay}>{t('idle.stay')}</AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}
