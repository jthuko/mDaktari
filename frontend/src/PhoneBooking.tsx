import { useState, type FormEvent } from 'react'
import { api, inputData, useAction } from './account-api'
import LocationFields, { type ServiceArea } from './LocationFields'
import { money } from './payment-money'
import { PaymentSummary, type Quote, type VisitPayment } from './SimulatedPayments'
import { TimeZoneHint } from './VisitPage'
import { localTime } from './visit-time'

const endpoint = 'staff/phone-bookings'
const statuses: Record<string, string> = {
  AwaitingPayment: 'Awaiting payment', Awaiting: 'Awaiting a clinician', Confirmed: 'Clinician confirmed',
  NoMatch: 'No match', Cancelled: 'Cancelled', Completed: 'Completed', Disputed: 'Under staff review',
}

type Preview = { quote: Quote | null; county: string; startsAt: string; timeZoneId: string }
type Booking = { id: string; status: string; canHold: boolean; payment: VisitPayment | null }

function readDraft(data: ReturnType<typeof inputData>, requestKey: string, forSomeoneElse: boolean) {
  return {
    callbackNumber: String(data.callbackNumber),
    visit: {
      requestKey, forSomeoneElse, countryCode: String(data.countryCode), countyCode: Number(data.countyCode),
      profession: String(data.profession), town: String(data.town), address: String(data.address),
      localStart: String(data.time), recipientName: forSomeoneElse ? String(data.recipientName) : null,
      authorizedCaregiver: forSomeoneElse && data.authority === 'on',
    },
  }
}

export default function PhoneBooking() {
  const [area, setArea] = useState<ServiceArea | null>(null)
  const [caregiver, setCaregiver] = useState(false)
  const [requestKey] = useState(() => crypto.randomUUID())
  const [review, setReview] = useState<(ReturnType<typeof readDraft> & Preview) | null>(null)
  const [booking, setBooking] = useState<Booking | null>(null)
  const { error, busy, run } = useAction()

  function preview(event: FormEvent<HTMLFormElement>) {
    const draft = readDraft(inputData(event), requestKey, caregiver)
    void run(async () => {
      const quote = await api<Preview>(endpoint + '/quote', 'POST', draft.visit)
      setReview({ ...draft, ...quote })
    })
  }

  function refresh(id: string, hold = false) {
    void run(async () => {
      if (hold) await api(endpoint + '/' + id + '/hold', 'POST')
      setBooking(await api<Booking>(endpoint + '/' + id))
    })
  }

  return <>
    <h1>Assist a caller</h1>
    {!booking && <div hidden={review !== null}>
      <form onSubmit={preview}>
        <label>Callback number<input name="callbackNumber" type="tel" autoComplete="off" required minLength={7} maxLength={40} /></label>
        <label>Visit for<select value={caregiver ? 'other' : 'self'} onChange={event => setCaregiver(event.target.value === 'other')}>
          <option value="self">Caller</option><option value="other">Someone the caller cares for</option>
        </select></label>
        {caregiver && <>
          <label>Recipient name<input name="recipientName" required maxLength={160} /></label>
          <label className="check"><input name="authority" type="checkbox" required /> The caller is authorized to request this visit.</label>
        </>}
        <LocationFields onLocationChange={setArea} />
        <label>Clinician type<select name="profession"><option>Doctor</option><option>Nurse</option><option>Physiotherapist</option></select></label>
        <label>Town or neighbourhood<input name="town" required maxLength={120} /></label>
        <label>Visit address or landmark<textarea name="address" required maxLength={350} /></label>
        <label>Preferred date and time<input name="time" type="datetime-local" aria-describedby="phone-visit-time-zone" required /></label>
        <TimeZoneHint area={area} id="phone-visit-time-zone" />
        <button className="button" disabled={busy}>Review with caller</button>
      </form>
    </div>}

    {review && !booking && <section className="review-card" aria-label="Read back visit details">
      <h2>Read back to the caller</h2>
      <p>Callback {review.callbackNumber}</p>
      <p>{review.visit.profession} visit for {review.visit.recipientName ?? 'the caller'}</p>
      <p>{review.visit.town}, {review.county}, Kenya</p>
      <p>{review.visit.address}</p>
      <p>{localTime(review.startsAt, review.timeZoneId)}</p>
      <p>{review.quote
        ? 'Consultation ' + money(review.quote.consultationMinor ?? review.quote.totalMinor, 'KES') +
          ' · Travel ' + money(review.quote.travelMinor ?? 0, 'KES') + ' · Total ' + money(review.quote.totalMinor, 'KES')
        : 'No payment hold is required for this request.'}</p>
      <form onSubmit={event => {
        const data = inputData(event)
        void run(async () => {
          const result = await api<Booking>(endpoint, 'POST', {
            callbackNumber: review.callbackNumber, callerAgreed: data.agreed === 'on',
            visit: { ...review.visit, quotedRevision: review.quote?.revision, quotedTotalMinor: review.quote?.totalMinor, quotedCurrency: review.quote?.currency },
          })
          setBooking(result)
          setReview(null)
        })
      }}>
        <label className="check"><input name="agreed" type="checkbox" required /> The caller agrees to the visit request and any quoted total.</label>
        <div className="hero-actions">
          <button className="button" disabled={busy}>Submit request</button>
          <button className="text-button" type="button" disabled={busy} onClick={() => setReview(null)}>Edit visit details</button>
        </div>
      </form>
    </section>}

    {booking && <section className="review-card" aria-label="Booking result">
      <h2>Booking result</h2>
      <p>Booking reference <strong>{booking.id}</strong></p>
      <p role="status"><strong>{statuses[booking.status] ?? booking.status}</strong></p>
      {booking.payment && <PaymentSummary payment={booking.payment} />}
      {booking.status === 'AwaitingPayment' && booking.payment?.pendingOperationId &&
        <p>The worker will verify the simulated hold. Refresh to check the result.</p>}
      <div className="hero-actions">
        {booking.canHold && <button className="button" disabled={busy} onClick={() => refresh(booking.id, true)}>Request simulated hold</button>}
        <button className="text-button" disabled={busy} onClick={() => refresh(booking.id)}>Refresh status</button>
        <a href="/staff/phone-bookings">Assist another caller</a>
      </div>
      <p>Use the reference for internal lookup. Caller verification is required before disclosing details on a follow-up call.</p>
    </section>}
    {error && <p role="alert">{error}</p>}
  </>
}
