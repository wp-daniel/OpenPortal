import { useMutation, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Fingerprint, Loader2, Smartphone } from 'lucide-react'
import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import { z } from 'zod'
import { Link, useLocation, useSearchParams } from 'react-router-dom'
import { authApi, TWO_FACTOR_REQUIRED, TWO_FACTOR_SESSION_EXPIRED } from '@/api/auth'
import { ApiError } from '@/api/client'
import { ACCOUNT_PENDING_APPROVAL, EMAIL_NOT_CONFIRMED, registrationApi } from '@/api/registration'
import { ExternalSignInButtons } from '@/components/ExternalProviders'
import { FormField } from '@/components/FormField'
import { OTP_LENGTH, OtpCodeInput } from '@/components/OtpCodeInput'
import { Section } from '@/components/Section'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { SESSION_QUERY_KEY, useSession } from '@/hooks/useSession'
import { notify } from '@/hooks/useToast'
import { useI18n } from '@/i18n/useI18n'
import type { TFunction } from '@/i18n/store'
import { zodFieldErrors } from '@/lib/forms'
import { serverReturnUrl } from '@/lib/returnUrl'
import { getPasskey, isPasskeyCancelled, passkeysSupported } from '@/lib/webauthn'

const PASSKEY_REQUIRED = 'identity.passkey_required'

/**
 * Sign-in.
 *
 * The schema checks only what the client can judge. Password complexity is deliberately not enforced here:
 * the authoritative policy is published by the server and enforced by the user store, and a client copy would
 * either drift or reject passwords the server would have accepted.
 *
 * An account with an authenticator app gets a second step: the server answers the password with
 * `identity.two_factor_required` and remembers the half-done sign-in in a short-lived cookie, so the code step
 * only sends the code.
 *
 * Navigation after success is not done here: invalidating the session makes <PublicOnlyRoute> redirect to
 * the page the user originally asked for (or Home).
 */
const makeSchema = (t: TFunction) =>
  z.object({
    email: z.string().min(1, t('validation.emailRequired')).email(t('validation.emailInvalid')),
    password: z.string().min(1, t('validation.passwordRequired')),
    rememberMe: z.boolean(),
  })

type Fields = z.infer<ReturnType<typeof makeSchema>>

export function SignInPage() {
  const [searchParams, setSearchParams] = useSearchParams()
  const { t } = useI18n()

  // Set once the password was accepted and the account still needs its code. A sign-in through Google or Microsoft
  // comes back here with step=two-factor for the same reason.
  const [codeStep, setCodeStep] = useState<{ rememberMe: boolean } | null>(() =>
    searchParams.get('step') === 'two-factor' ? { rememberMe: false } : null,
  )

  // An external sign-in that did not complete comes back with its reason; it is said once, then dropped from the URL.
  useEffect(() => {
    const error = searchParams.get('externalError')
    const notice = searchParams.get('notice')

    if (!error && !notice && !searchParams.has('step')) {
      return
    }

    if (error) {
      notify.error(t('signIn.external.failed'), t(`error.${error}`))
    } else if (notice === 'approval_pending') {
      notify.warning(t('signIn.pendingApproval.title'), t('signIn.pendingApproval.description'))
    }

    const next = new URLSearchParams(searchParams)
    next.delete('externalError')
    next.delete('notice')
    next.delete('step')
    setSearchParams(next, { replace: true })
  }, [searchParams, setSearchParams, t])

  return codeStep ? (
    <TwoFactorStep rememberMe={codeStep.rememberMe} onBack={() => setCodeStep(null)} />
  ) : (
    <PasswordStep onTwoFactorRequired={(rememberMe) => setCodeStep({ rememberMe })} />
  )
}

function PasswordStep({ onTwoFactorRequired }: { onTwoFactorRequired: (rememberMe: boolean) => void }) {
  const { session, user } = useSession()
  const location = useLocation()
  // An application asked for a new sign-in while the person is signed in (see PublicOnlyRoute): the same form, with
  // their address filled in.
  const reauth = user !== null && new URLSearchParams(location.search).get('reauth') === '1'
  const requireMultiFactor = reauth && new URLSearchParams(location.search).get('mfa') === '1'
  const [fields, setFields] = useState<Fields>({ email: reauth ? (user?.email ?? '') : '', password: '', rememberMe: false })
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<keyof Fields, string>>>({})
  const [rejected, setRejected] = useState(false)
  const emailInput = useRef<HTMLInputElement>(null)
  const passwordInput = useRef<HTMLInputElement>(null)
  const queryClient = useQueryClient()
  const { t } = useI18n()
  const schema = useMemo(() => makeSchema(t), [t])
  const [unconfirmed, setUnconfirmed] = useState<string | null>(null)

  useEffect(() => {
    if (fieldErrors.email) emailInput.current?.focus()
    else if (fieldErrors.password) passwordInput.current?.focus()
  }, [fieldErrors])

  // Where an external sign-in lands: back to the application that started it, or to the page that sent here.
  const returnUrl = serverReturnUrl(location.search) ?? (location.state as { from?: string } | null)?.from ?? null

  const resend = useMutation({
    mutationFn: (email: string) => registrationApi.resendConfirmation(email),
    onSuccess: () => notify.success(t('confirmEmail.resent'), t('confirmEmail.resentDescription')),
  })

  const passkey = useMutation({
    mutationFn: async () => {
      const options = await authApi.passkeyOptions()
      const credential = await getPasskey(options)

      return authApi.loginPasskey(credential, fields.rememberMe)
    },
    meta: { handlesErrors: true },
    onSuccess: () => finishSignIn(),
    onError: (error) => {
      if (isPasskeyCancelled(error)) {
        return
      }

      if (error instanceof ApiError && error.isUnauthenticated) {
        notify.error(t('signIn.failed'), t('signIn.passkeyRejected'))
      } else {
        notify.fromError(error, t('signIn.failed'))
      }
    },
  })

  const signIn = useMutation({
    mutationFn: (values: Fields) => authApi.login(values.email, values.password, values.rememberMe, requireMultiFactor),
    meta: { handlesErrors: true },
    onSuccess: () => finishSignIn(),
    onError: (error, values) => {
      if (error instanceof ApiError && error.problem?.errorCode === TWO_FACTOR_REQUIRED) {
        onTwoFactorRequired(values.rememberMe)

        return
      }

      // These two are only told to whoever knew the password, so they can be explained plainly.
      if (error instanceof ApiError && error.problem?.errorCode === ACCOUNT_PENDING_APPROVAL) {
        notify.warning(t('signIn.pendingApproval.title'), t('signIn.pendingApproval.description'))

        return
      }

      if (error instanceof ApiError && error.problem?.errorCode === EMAIL_NOT_CONFIRMED) {
        setUnconfirmed(values.email)

        return
      }

      // The account must use its passkey: the password was right, but alone it is not enough.
      if (error instanceof ApiError && error.problem?.errorCode === PASSKEY_REQUIRED) {
        notify.warning(t('signIn.passkeyRequired.title'), t('signIn.passkeyRequired.description'))

        return
      }

      // The server deliberately does not say which of the two fields was wrong, so this text must not imply
      // that either one was. Echoing "unknown email" would confirm which addresses exist.
      if (error instanceof ApiError && error.isUnauthenticated) {
        setRejected(true)
      } else {
        notify.fromError(error, t('signIn.failed'))
      }
    },
  })

  function submit(event: FormEvent) {
    event.preventDefault()
    setRejected(false)

    const parsed = schema.safeParse(fields)

    if (!parsed.success) {
      setFieldErrors(zodFieldErrors<keyof Fields>(parsed.error))

      return
    }

    setFieldErrors({})
    setUnconfirmed(null)
    signIn.mutate(parsed.data)
  }

  function finishSignIn() {
    const back = requireMultiFactor ? serverReturnUrl(location.search) : null
    if (back) {
      window.location.replace(back)
      return
    }

    return queryClient.invalidateQueries({ queryKey: SESSION_QUERY_KEY })
  }

  const serverErrors = signIn.error instanceof ApiError ? signIn.error.fieldErrors : {}

  return (
    <Section
      title={reauth ? t('signIn.reauth.title') : t('signIn.title')}
      description={reauth ? t('signIn.reauth.description') : t('signIn.description')}
      className="bg-card/80 shadow-lg backdrop-blur"
    >
      <form onSubmit={submit} noValidate className="grid gap-5">
        <FormField label={t('common.email')} htmlFor="email" error={fieldErrors.email ?? serverErrors.email?.[0]}>
          <Input
            ref={emailInput}
            name="email"
            type="email"
            autoComplete="username"
            required
            value={fields.email}
            onChange={(event) => setFields({ ...fields, email: event.target.value })}
          />
        </FormField>

        <FormField
          label={t('common.password')}
          htmlFor="password"
          error={fieldErrors.password ?? serverErrors.password?.[0]}
          action={
            session.registration.passwordReset ? (
              <Link to="/forgot-password" className="text-muted-foreground hover:text-foreground text-xs underline-offset-2 hover:underline">
                {t('signIn.forgotPassword')}
              </Link>
            ) : undefined
          }
        >
          <Input
            ref={passwordInput}
            name="password"
            type="password"
            autoComplete="current-password"
            required
            value={fields.password}
            onChange={(event) => setFields({ ...fields, password: event.target.value })}
          />
        </FormField>

        <div className="flex items-center gap-2">
          <Checkbox
            id="rememberMe"
            checked={fields.rememberMe}
            onCheckedChange={(checked) => setFields({ ...fields, rememberMe: checked === true })}
          />
          <Label htmlFor="rememberMe" className="font-normal">
            {t('signIn.remember')}
          </Label>
        </div>

        {rejected && <p role="alert" className="text-destructive text-sm">{t('signIn.rejected')}</p>}

        <Button type="submit" disabled={signIn.isPending} className="w-full">
          {signIn.isPending && <Loader2 className="animate-spin" />}
          {signIn.isPending ? t('signIn.submitting') : t('signIn.submit')}
        </Button>

        {((session.registration.passkeys && passkeysSupported()) || session.registration.externalProviders.length > 0) && (
          <div className="text-muted-foreground flex items-center gap-3 text-xs uppercase">
            <span className="bg-border h-px flex-1" />
            {t('signIn.or')}
            <span className="bg-border h-px flex-1" />
          </div>
        )}

        {session.registration.passkeys && passkeysSupported() && (
          <Button variant="outline" className="w-full" disabled={passkey.isPending} onClick={() => passkey.mutate()}>
            {passkey.isPending ? <Loader2 className="animate-spin" /> : <Fingerprint />}
            {t('signIn.withPasskey')}
          </Button>
        )}

        <ExternalSignInButtons
          providers={session.registration.externalProviders}
          returnUrl={returnUrl}
          rememberMe={fields.rememberMe}
        />

        {unconfirmed && (
          <div role="alert" className="bg-warning/10 grid gap-2 rounded-lg border p-3 text-sm">
            <p>{t('signIn.unconfirmed')}</p>
            <Button
              variant="outline"
              size="sm"
              className="justify-self-start"
              disabled={resend.isPending}
              onClick={() => resend.mutate(unconfirmed)}
            >
              {resend.isPending && <Loader2 className="animate-spin" />}
              {t('confirmEmail.resend')}
            </Button>
          </div>
        )}

        {session.registration.enabled && (
          <p className="text-muted-foreground text-center text-sm">
            {t('signIn.noAccount')}{' '}
            <Link to="/register" className="text-foreground underline underline-offset-2">
              {t('signIn.register')}
            </Link>
          </p>
        )}
      </form>
    </Section>
  )
}

/**
 * The second step: the six digits from the authenticator app (submitted as soon as the sixth is typed), or a
 * recovery code for someone without their phone.
 */
function TwoFactorStep({ rememberMe, onBack }: { rememberMe: boolean; onBack: () => void }) {
  const queryClient = useQueryClient()
  const location = useLocation()
  const { t } = useI18n()
  const [useRecoveryCode, setUseRecoveryCode] = useState(false)
  const [code, setCode] = useState('')
  const [rememberBrowser, setRememberBrowser] = useState(false)
  const [error, setError] = useState<string | undefined>()

  const verify = useMutation({
    mutationFn: (value: string) =>
      authApi.loginTwoFactor({ code: value, useRecoveryCode, rememberMe, rememberBrowser }),
    meta: { handlesErrors: true },
    onSuccess: () => {
      const back = new URLSearchParams(location.search).get('mfa') === '1' ? serverReturnUrl(location.search) : null
      if (back) {
        window.location.replace(back)
        return
      }

      return queryClient.invalidateQueries({ queryKey: SESSION_QUERY_KEY })
    },
    onError: (failure) => {
      if (failure instanceof ApiError && failure.problem?.errorCode === TWO_FACTOR_SESSION_EXPIRED) {
        notify.warning(t('signIn.twoFactor.expired'))
        onBack()

        return
      }

      // A wrong code is shown under the boxes, which are cleared for the next try; anything else (a lockout,
      // a network fault) is a toast.
      if (failure instanceof ApiError && failure.problem?.errorCode === 'identity.two_factor_code_invalid') {
        setError(useRecoveryCode ? t('signIn.twoFactor.recoveryInvalid') : t('signIn.twoFactor.invalid'))
        setCode('')

        return
      }

      notify.fromError(failure, t('signIn.failed'))
    },
  })

  function submit(event?: FormEvent) {
    event?.preventDefault()

    const value = code.trim()

    if (useRecoveryCode ? value.length === 0 : value.length !== OTP_LENGTH) {
      setError(useRecoveryCode ? t('signIn.twoFactor.recoveryRequired') : t('signIn.twoFactor.required'))

      return
    }

    setError(undefined)
    verify.mutate(value)
  }

  function switchMode() {
    setUseRecoveryCode(!useRecoveryCode)
    setCode('')
    setError(undefined)
  }

  return (
    <Section
      title={
        <span className="flex items-center gap-2">
          <Smartphone className="size-5" />
          {t('signIn.twoFactor.title')}
        </span>
      }
      description={useRecoveryCode ? t('signIn.twoFactor.recoveryDescription') : t('signIn.twoFactor.description')}
      className="bg-card/80 shadow-lg backdrop-blur"
    >
      <form onSubmit={submit} noValidate className="grid gap-5">
        {useRecoveryCode ? (
          <FormField label={t('signIn.twoFactor.recoveryLabel')} htmlFor="recoveryCode" error={error}>
            <Input
              name="recoveryCode"
              autoComplete="off"
              autoFocus
              spellCheck={false}
              className="font-mono"
              value={code}
              onChange={(event) => setCode(event.target.value)}
            />
          </FormField>
        ) : (
          <div className="grid justify-items-center gap-2">
            <OtpCodeInput
              aria-label={t('signIn.twoFactor.codeLabel')}
              aria-describedby={error ? 'twoFactorCode-error' : undefined}
              autoFocus
              value={code}
              onChange={(value) => {
                setCode(value)
                setError(undefined)
              }}
              onComplete={(value) => verify.mutate(value)}
              disabled={verify.isPending}
              invalid={error !== undefined}
            />
            {error && (
              <p id="twoFactorCode-error" className="text-destructive text-sm">
                {error}
              </p>
            )}
          </div>
        )}

        {!useRecoveryCode && (
          <div className="flex items-center gap-2">
            <Checkbox
              id="rememberBrowser"
              checked={rememberBrowser}
              onCheckedChange={(checked) => setRememberBrowser(checked === true)}
            />
            <Label htmlFor="rememberBrowser" className="font-normal">
              {t('signIn.twoFactor.rememberBrowser')}
            </Label>
          </div>
        )}

        <Button type="submit" disabled={verify.isPending} className="w-full">
          {verify.isPending && <Loader2 className="animate-spin" />}
          {verify.isPending ? t('signIn.twoFactor.verifying') : t('signIn.twoFactor.verify')}
        </Button>

        <div className="flex flex-wrap items-center justify-between gap-2">
          <Button variant="ghost" size="sm" onClick={onBack}>
            <ArrowLeft />
            {t('signIn.twoFactor.back')}
          </Button>
          <Button variant="link" size="sm" className="px-0" onClick={switchMode}>
            {useRecoveryCode ? t('signIn.twoFactor.useApp') : t('signIn.twoFactor.useRecovery')}
          </Button>
        </div>
      </form>
    </Section>
  )
}
