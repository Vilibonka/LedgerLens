export function formatTry(minor: string) {
  const negative = minor.startsWith("-")
  const digits = (negative ? minor.slice(1) : minor).padStart(3, "0")
  const units = digits.slice(0, -2).replace(/\B(?=(\d{3})+(?!\d))/g, ",")
  return `${negative ? "−" : ""}${units}.${digits.slice(-2)} TRY`
}
