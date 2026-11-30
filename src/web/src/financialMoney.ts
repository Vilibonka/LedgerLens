export function formatTry(minor: string) {
  const negative = minor.startsWith("-")
  const digits = (negative ? minor.slice(1) : minor).padStart(3, "0")
  const units = digits.slice(0, -2).replace(/\B(?=(\d{3})+(?!\d))/g, ",")
  return `${negative ? "−" : ""}${units}.${digits.slice(-2)} TRY`
}

const rulePercent = new Intl.NumberFormat("en", { style: "percent", maximumFractionDigits: 6 })

export function formatRuleRate(rate: string | number) {
  return rulePercent.format(Number(rate))
}
