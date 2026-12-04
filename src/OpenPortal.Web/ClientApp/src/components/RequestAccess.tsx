import { useMutation } from '@tanstack/react-query'
import { Clock, KeyRound, Loader2, RefreshCw, Undo2, XCircle } from 'lucide-react'
import { useId, useState, type FormEvent } from 'react'
import { myAccessRequestsApi } from '@/api/requests'
import type { RequestableApplication } from '@/api/types'
import { FormField } from '@/components/FormField'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from '@/components/ui/dialog'
import { Textarea } from '@/components/ui/textarea'
import { notify } from '@/hooks/useToast'
import { formatRelative } from '@/i18n/store'
import { useI18n } from '@/i18n/useI18n'
import { useRequestRefresh } from '@/lib/access'
import { reportFormError } from '@/lib/forms'

/** Longest reason a request may carry (`AccessRequest.ReasonMaxLength` on the server). */
const REASON_MAX_LENGTH = 500

type RequestApplication = Pick<RequestableApplication, 'id' | 'displayName' | 'latestRequest'>
type RequestAction = 'request' | 'renew'

/** Lets the user ask for access, extend a grant, or see and withdraw a pending request. */
export function RequestAccessControl({
  application,
  action = 'request',
}: {
  application: RequestApplication
  action?: RequestAction | null
}) {
  const { t } = useI18n()
  const refresh = useRequestRefresh()
  const [asking, setAsking] = useState(false)
  const latest = application.latestRequest
  const renewal = action === 'renew'

  const cancel = useMutation({
    mutationFn: (id: string) => myAccessRequestsApi.cancel(id),
    onSuccess: async () => {
      notify.success(t('requests.cancelled'), application.displayName)
      await refresh()
    },
  })

  if (latest?.status === 'pending') {
    return (
      <div className="grid gap-2">
        <Badge variant="warning" className="gap-1">
          <Clock />
          {t(latest.renewalOfExpiresAtUtc ? 'requests.renewalPendingSince' : 'requests.pendingSince', {
            when: formatRelative(latest.createdAtUtc),
          })}
        </Badge>
        <Button variant="ghost" size="sm" className="justify-self-start" disabled={cancel.isPending} onClick={() => cancel.mutate(latest.id)}>
          <Undo2 />
          {t('requests.cancel')}
        </Button>
      </div>
    )
  }

  return (
    <div className="grid gap-2">
      {latest?.status === 'rejected' && (
        <div className="text-muted-foreground grid gap-1 text-xs">
          <span className="text-destructive flex items-center gap-1 font-medium">
            <XCircle className="size-3.5" />
            {t('requests.rejectedOn', { when: formatRelative(latest.decidedAtUtc ?? latest.createdAtUtc) })}
          </span>
          {latest.decisionNote && <span className="italic">“{latest.decisionNote}”</span>}
        </div>
      )}

      {action && (
        <Dialog open={asking} onOpenChange={setAsking}>
          <DialogTrigger asChild>
            <Button size="sm" variant="outline" className="justify-self-start">
              {renewal ? <RefreshCw /> : <KeyRound />}
              {renewal ? t('requests.renew') : latest?.status === 'rejected' ? t('requests.askAgain') : t('requests.ask')}
            </Button>
          </DialogTrigger>
          <DialogContent>
            {asking && <RequestForm application={application} renewal={renewal} onDone={() => setAsking(false)} />}
          </DialogContent>
        </Dialog>
      )}
    </div>
  )
}

/** The dialog body: why the user needs the application, for the reviewer. */
function RequestForm({ application, renewal, onDone }: { application: RequestApplication; renewal: boolean; onDone: () => void }) {
  const { t } = useI18n()
  const refresh = useRequestRefresh()
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | undefined>()
  const formId = useId()

  const submit = useMutation({
    mutationFn: () => myAccessRequestsApi.submit(application.id, reason.trim() || null, renewal),
    meta: { handlesErrors: true },
    onSuccess: async () => {
      notify.success(
        t(renewal ? 'requests.renewalSent' : 'requests.sent'),
        renewal ? t('requests.dialogDescription') : t('requests.sentDescription', { application: application.displayName }),
      )
      onDone()
      await refresh()
    },
    onError: (failure) => reportFormError(failure, t('requests.failed')),
  })

  function send(event: FormEvent) {
    event.preventDefault()

    if (reason.trim().length > REASON_MAX_LENGTH) {
      setError(t('requests.reasonMax', { max: REASON_MAX_LENGTH }))

      return
    }

    setError(undefined)
    submit.mutate()
  }

  return (
    <>
      <DialogHeader>
        <DialogTitle>{t(renewal ? 'requests.renewalTitle' : 'requests.dialogTitle', { application: application.displayName })}</DialogTitle>
        <DialogDescription>{t('requests.dialogDescription')}</DialogDescription>
      </DialogHeader>

      <form id={formId} onSubmit={send} noValidate aria-busy={submit.isPending} className="grid items-start gap-5">
        <FormField label={t('requests.reason')} htmlFor={formId + '-reason'} hint={t('requests.reasonHint')} error={error}>
          <Textarea
            rows={4}
            maxLength={REASON_MAX_LENGTH}
            value={reason}
            onChange={(event) => setReason(event.target.value)}
          />
        </FormField>
      </form>

      <DialogFooter>
        <Button variant="outline" onClick={onDone}>
          {t('common.cancel')}
        </Button>
        <Button type="submit" form={formId} disabled={submit.isPending}>
          {submit.isPending && <Loader2 className="animate-spin" />}
          {t('requests.send')}
        </Button>
      </DialogFooter>
    </>
  )
}
