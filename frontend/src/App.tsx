import { FormEvent, useEffect, useState } from "react";

type RoomState = { ticket: string; position: number; admitted: boolean };
type Registration = { id: string; status: string };

const wait = (milliseconds: number) =>
  new Promise((resolve) => window.setTimeout(resolve, milliseconds));

export default function App() {
  const [room, setRoom] = useState<RoomState | null>(null);
  const [registration, setRegistration] = useState<Registration | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  async function joinRoom() {
    setBusy(true);
    setError("");
    try {
      const response = await fetch("/api/waiting-room", { method: "POST" });
      if (!response.ok) throw new Error("No fue posible ingresar a la sala de espera.");
      const result = await response.json() as { ticket: string; position: number };
      setRoom({ ...result, admitted: false });
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Error de conexión.");
    } finally {
      setBusy(false);
    }
  }

  useEffect(() => {
    if (!room || room.admitted) return;
    let cancelled = false;
    const poll = async () => {
      while (!cancelled) {
        try {
          const response = await fetch(`/api/waiting-room/${room.ticket}`);
          if (response.ok) {
            const state = await response.json() as { admitted: boolean; position: number };
            if (!cancelled) setRoom((current) => current && ({ ...current, ...state }));
            if (state.admitted) return;
          } else if (response.status === 404) {
            if (!cancelled) setError("Tu turno expiró. Vuelve a ingresar a la sala.");
            return;
          }
        } catch {
          // A transient network issue is retried on the next poll.
        }
        await wait(2000);
      }
    };
    void poll();
    return () => { cancelled = true; };
  }, [room?.ticket, room?.admitted]);

  async function submitRegistration(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!room?.admitted) return;
    setBusy(true);
    setError("");
    const form = new FormData(event.currentTarget);
    try {
      const response = await fetch("/api/registrations", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-Waiting-Room-Ticket": room.ticket,
        },
        body: JSON.stringify({
          fullName: form.get("fullName"),
          email: form.get("email"),
          eventId: form.get("eventId"),
        }),
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok) {
        if ([403, 409, 503].includes(response.status)) setRoom(null);
        throw new Error(result.error ?? "No se pudo completar el registro.");
      }
      setRegistration(result as Registration);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Error de conexión.");
    } finally {
      setBusy(false);
    }
  }

  useEffect(() => {
    if (!registration || registration.status === "completed") return;
    let cancelled = false;
    let timer: number | undefined;

    const poll = async () => {
      try {
        const response = await fetch(`/api/registrations/${registration.id}`);
        if (response.ok) {
          const current = await response.json() as Registration;
          if (!cancelled) setRegistration(current);
        }
      } catch {
        if (!cancelled) setError("No pudimos consultar el estado. Seguiremos intentando.");
      }

      if (!cancelled) timer = window.setTimeout(() => void poll(), 2000);
    };

    void poll();
    return () => {
      cancelled = true;
      if (timer !== undefined) window.clearTimeout(timer);
    };
  }, [registration?.id, registration?.status]);

  return (
    <main className="shell">
      <div className="card">
        <div className="eyebrow"><span className="pulse" /> REGISTRO OFICIAL</div>
        <h1>Tu próximo<br /><span>gran momento.</span></h1>
        <p className="intro">Un lugar seguro para registrarte, incluso cuando todos llegan al mismo tiempo.</p>

        {registration ? (
          <section className="notice success" aria-live="polite">
            <div className="status-icon">✓</div>
            <h2>{registration.status === "completed" ? "Registro confirmado" : "Registro recibido"}</h2>
            <p>{registration.status === "completed"
              ? "Tu información quedó guardada correctamente."
              : "Estamos procesando tu registro. Esta página se actualizará automáticamente."}</p>
            <code>Folio: {registration.id}</code>
          </section>
        ) : !room ? (
          <button className="primary" onClick={joinRoom} disabled={busy}>
            {busy ? "Conectando..." : "Comenzar registro"} <span aria-hidden="true">→</span>
          </button>
        ) : !room.admitted ? (
          <section className="notice waiting" aria-live="polite">
            <div className="spinner" />
            <h2>Estás en la fila</h2>
            <p>Estamos habilitando el acceso de forma segura para mantener el sistema estable.</p>
            {room.position > 0 && <strong>Personas antes de ti: {room.position - 1}</strong>}
          </section>
        ) : (
          <form onSubmit={submitRegistration}>
            <div className="admitted"><span>✓</span> Tu turno está listo</div>
            <label>Nombre completo<input name="fullName" minLength={2} maxLength={100} required placeholder="Ej. Alex Rivera" /></label>
            <label>Correo electrónico<input name="email" type="email" maxLength={254} required placeholder="alex@correo.com" /></label>
            <label>Identificador del evento<input name="eventId" minLength={1} maxLength={100} required placeholder="concierto-2026" /></label>
            <button className="primary" disabled={busy}>{busy ? "Enviando..." : "Confirmar registro"} <span aria-hidden="true">→</span></button>
          </form>
        )}
        {error && <p className="error" role="alert">{error}</p>}
        <footer><span>Plataforma protegida</span><span>·</span><span>Alta demanda, sin estrés</span></footer>
      </div>
      <aside className="visual" aria-hidden="true">
        <div className="orb orb-one" /><div className="orb orb-two" />
        <div className="visual-copy"><span>DISEÑADO PARA ESCALAR</span><p>Miles de personas.<br />Un solo flujo confiable.</p></div>
        <div className="visual-bottom">RESILIENTE POR DISEÑO <span>✳</span></div>
      </aside>
    </main>
  );
}
