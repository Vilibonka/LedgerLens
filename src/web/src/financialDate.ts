const timestamp = new Intl.DateTimeFormat("en", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" })

export function formatTimestamp(value: string) {
  return `${timestamp.format(new Date(value))} UTC`
}
