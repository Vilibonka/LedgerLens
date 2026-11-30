const businessDate = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeZone: "UTC" })
const timestamp = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" })

export function formatDate(value: string) {
  return businessDate.format(new Date(value))
}

export function formatTimestamp(value: string) {
  return `${timestamp.format(new Date(value))} UTC`
}
