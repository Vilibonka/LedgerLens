export function SourceReference({ reference }: { reference: string }) {
  // ruleid: ledgerlens-react-raw-html
  const raw = <span dangerouslySetInnerHTML={{ __html: reference }} />
  // ok: ledgerlens-react-raw-html
  const text = <span>{reference}</span>
  return { raw, text }
}
