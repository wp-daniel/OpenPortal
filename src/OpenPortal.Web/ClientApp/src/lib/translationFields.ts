import type { LanguageInfo } from '@/i18n/store'

/** Match saved texts to the advertised codes and retain texts for languages no longer advertised. */
export function translationFields(
  languages: readonly LanguageInfo[],
  texts: readonly { language: string; title: string; body: string | null }[] = [],
): Record<string, { title: string; body: string }> {
  const advertisedCodes = new Map(languages.map(({ code }) => [code.toLowerCase(), code]))

  return Object.fromEntries([
    ...languages.map(({ code }) => [code, { title: '', body: '' }] as const),
    ...texts.map(({ language, title, body }) => [
      advertisedCodes.get(language.toLowerCase()) ?? language,
      { title, body: body ?? '' },
    ] as const),
  ])
}
