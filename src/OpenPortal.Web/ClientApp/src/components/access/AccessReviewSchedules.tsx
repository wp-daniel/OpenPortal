import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CalendarClock, Pencil, Plus } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { accessKeys, applicationsApi } from '@/api/access'
import { reviewKeys, reviewsApi, type AccessReviewSchedule } from '@/api/reviews'
import { GroupPicker, type PickedPrincipal } from '@/components/access/PrincipalPicker'
import { FormField } from '@/components/FormField'
import { Section } from '@/components/Section'
import { ErrorPanel, LoadingState } from '@/components/StatePanels'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group'
import { notify } from '@/hooks/useToast'
import { formatDate } from '@/i18n/store'
import { useI18n } from '@/i18n/useI18n'
import { fromLocalInput, toLocalInput } from '@/lib/dateInput'
import { describeError } from '@/lib/errors'

export function AccessReviewSchedules() {
  const { t } = useI18n()
  const [dialog, setDialog] = useState<{ schedule?: AccessReviewSchedule } | null>(null)
  const schedules = useQuery({ queryKey: reviewKeys.schedules, queryFn: ({ signal }) => reviewsApi.schedules(signal) })

  return (
    <Section title={t('reviews.schedules.title')} description={t('reviews.schedules.description')}>
      {schedules.isPending && <LoadingState />}
      {schedules.isError && <ErrorPanel message={describeError(schedules.error)} onRetry={() => void schedules.refetch()} />}
      {schedules.data && (
        <div className="space-y-3">
          {!!schedules.data.length && (
            <ul className="divide-y rounded-md border">
              {schedules.data.map((schedule) => (
                <li key={schedule.applicationId} className="flex flex-wrap items-center justify-between gap-3 p-3">
                  <div className="grid gap-1">
                    <span className="text-sm font-medium">{schedule.applicationName}</span>
                    <span className="text-muted-foreground text-xs">
                      {schedule.owner.name} · {t('reviews.schedules.every', { count: schedule.intervalDays })} ·{' '}
                      {t('reviews.schedules.next', { date: formatDate(schedule.nextRunAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })}
                    </span>
                  </div>
                  <Button size="sm" variant="outline" onClick={() => setDialog({ schedule })}>
                    <Pencil />
                    {t('common.edit')}
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <Button size="sm" variant="outline" onClick={() => setDialog({})}>
            <Plus />
            {t('reviews.schedules.add')}
          </Button>
        </div>
      )}
      <Dialog open={dialog !== null} onOpenChange={(open) => !open && setDialog(null)}>
        <DialogContent>
          {dialog && (
            <ScheduleForm
              schedule={dialog.schedule}
              scheduledApps={(schedules.data ?? []).map((schedule) => schedule.applicationId)}
              onClose={() => setDialog(null)}
            />
          )}
        </DialogContent>
      </Dialog>
    </Section>
  )
}

function ScheduleForm({
  schedule,
  scheduledApps,
  onClose,
}: {
  schedule?: AccessReviewSchedule | undefined
  scheduledApps: readonly string[]
  onClose: () => void
}) {
  const { t } = useI18n()
  const queryClient = useQueryClient()
  const [applicationId, setApplicationId] = useState(schedule?.applicationId ?? '')
  const [owner, setOwner] = useState<PickedPrincipal | null>(
    schedule ? { id: schedule.owner.id, label: schedule.owner.name } : null,
  )
  const [interval, setInterval] = useState(String(schedule?.intervalDays ?? 30))
  const [due, setDue] = useState(String(schedule?.dueDays ?? 7))
  const initialNext = toLocalInput(schedule?.nextRunAtUtc)
  const [next, setNext] = useState(initialNext)
  const applications = useQuery({
    queryKey: accessKeys.applications,
    queryFn: ({ signal }) => applicationsApi.list(signal),
    enabled: !schedule,
  })

  async function done() {
    await queryClient.invalidateQueries({ queryKey: reviewKeys.schedules })
    notify.success(t('reviews.schedules.saved'))
    onClose()
  }

  const save = useMutation({
    mutationFn: (ownerGroupId: string) => reviewsApi.saveSchedule(applicationId, {
      ownerGroupId,
      intervalDays: Number(interval),
      dueDays: Number(due),
      // The server keeps its current next run when the editor leaves the date alone.
      nextRunAtUtc: next === initialNext ? null : fromLocalInput(next),
    }),
    onSuccess: done,
  })
  const stop = useMutation({ mutationFn: reviewsApi.deleteSchedule, onSuccess: done })
  const busy = save.isPending || stop.isPending

  function submit(event: FormEvent) {
    event.preventDefault()
    if (owner && applicationId) {
      save.mutate(owner.id)
    }
  }

  return (
    <form onSubmit={submit} className="grid gap-4">
      <DialogHeader>
        <DialogTitle>{schedule?.applicationName ?? t('reviews.schedules.add')}</DialogTitle>
        <DialogDescription>{t('reviews.schedules.description')}</DialogDescription>
      </DialogHeader>
      {!schedule && (
        <fieldset className="grid gap-2">
          <legend className="mb-1 text-sm font-medium">{t('reviews.column.application')}</legend>
          {applications.isPending && <LoadingState />}
          {applications.isError && <ErrorPanel message={describeError(applications.error)} onRetry={() => void applications.refetch()} />}
          <RadioGroup value={applicationId} onValueChange={setApplicationId} className="max-h-40 overflow-y-auto">
            {applications.data?.filter((app) => app.status === 'active' && !scheduledApps.includes(app.id)).map((app) => (
              <div key={app.id} className="flex items-center gap-2">
                <RadioGroupItem value={app.id} id={`schedule-${app.id}`} />
                <Label htmlFor={`schedule-${app.id}`}>{app.displayName}</Label>
              </div>
            ))}
          </RadioGroup>
        </fieldset>
      )}
      <FormField label={t('reviews.schedules.owner')} htmlFor="schedule-owner">
        <GroupPicker id="schedule-owner" value={owner} onChange={setOwner} />
      </FormField>
      <div className="grid gap-4 sm:grid-cols-2">
        <FormField label={t('reviews.schedules.interval')} htmlFor="schedule-interval">
          <Input type="number" min={1} max={365} required value={interval} onChange={(event) => setInterval(event.target.value)} />
        </FormField>
        <FormField label={t('reviews.schedules.duration')} htmlFor="schedule-duration">
          <Input type="number" min={1} max={365} required value={due} onChange={(event) => setDue(event.target.value)} />
        </FormField>
      </div>
      <FormField label={t('reviews.schedules.nextLabel')} htmlFor="schedule-next" hint={t('reviews.schedules.nextHint')}>
        <Input type="datetime-local" value={next} onChange={(event) => setNext(event.target.value)} />
      </FormField>
      <DialogFooter>
        {schedule && (
          <Button variant="outline" disabled={busy} onClick={() => stop.mutate(schedule.applicationId)}>
            {t('reviews.schedules.stop')}
          </Button>
        )}
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button type="submit" disabled={!applicationId || !owner || busy}>
          <CalendarClock />
          {t('common.save')}
        </Button>
      </DialogFooter>
    </form>
  )
}
