using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Episodios;
using Visal.Domain.Urgencias;
using X = Visal.Application.Urgencias.UrgenciasDatosExtra;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 6A (alcance aprobado por nivel4 2026-12-05 con G1-G18): cierre con destino y reglas por tipo de egreso,
/// aviso a la autoridad (D25/D37), evaluacion psiquiatrica (D26), reconsulta (D41) y observacion sin episodio hijo
/// (Q1 c). El cierre es UNA transaccion (H5) que compone IEpisodioService.CerrarAsync(db) de la 8.1; los listeners
/// (D13) van despues del commit. Lo que no tiene columna va en Episodio.DatosExtraJson (claves en UrgenciasDatosExtra).
/// Auditoria y logs: solo ids, codigos y banderas (G16).
/// </summary>
public sealed partial class UrgenciasEpisodioService
{
    public const string MsgHijoNoDisponible =
        "El traspaso con episodio hijo no esta disponible en esta instalacion: registra el egreso sin episodio hijo o pasa al paciente a observacion.";
    public const string MsgHospitalizacionSoloIngreso =
        "El egreso a hospitalizacion se registra al ingresar al paciente a la cama, no desde el egreso de urgencias.";
    public const string MotivoFugaAbandono = "Paciente se fue (fuga/abandono)";
    public const string MotivoCerrado = "Episodio cerrado";
    public const string MotivoNnSinIdentificar = "Episodio cerrado sin identificar";
    public const int CertificadoDaneMax = 40;
    public const string MsgCertificanteOtraSede =
        "El medico certificante no esta vinculado a la sede del episodio. Elige uno de la lista o vinculalo en Profesionales > Sedes.";
    public const string MsgSinTiposCertificantes =
        "La sede no tiene tipos de profesional certificantes configurados: la direccion medica los define en Configuracion > Urgencias. Sin ellos no se registra el fallecimiento.";
    public const string MsgCertificanteTipoNoPermitido =
        "El tipo de profesional del medico certificante no esta autorizado para certificar fallecimientos en esta sede.";
    private const int CausaCodigoMax = 20;
    private const int CausaNombreMax = 300;
    private const int NotaEgresoMax = 2000;
    private const int CanalMax = 80;
    private const int RadicadoMax = 60;
    private const int NotaCortaMax = 500;

    // ---------- cierre ----------

    public async Task<UrgenciasEpisodioDto> CerrarAsync(CerrarUrgenciasCmd cmd, bool tienePermisoCerrar, bool tienePermisoSaltarLimpieza,
        bool tienePermisoEgresoMenor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        // G1: permisos antes de abrir la transaccion (fail-closed).
        if (!tienePermisoCerrar) throw new InvalidOperationException("Cerrar el episodio requiere el permiso urgencias.cerrar.");
        if (cmd.SaltarLimpieza && !tienePermisoSaltarLimpieza)
            throw new InvalidOperationException("Dejar el box disponible sin limpieza requiere el permiso ubicaciones.saltar_limpieza.");
        if (cmd.AutorizacionMenorDocumentoId is not null && !tienePermisoEgresoMenor)
            throw new InvalidOperationException("Autorizar el egreso de un menor sin acompanante requiere el permiso urgencias.egreso_menor_autorizar.");
        // Cierre de la Ola 8 (C1, D21): el egreso a hospitalizacion solo lo registra el ingreso a cama (CerrarPorIngresoAsync).
        if (cmd.TipoEgreso == EpisodioTipoEgreso.Hospitalizacion) throw new InvalidOperationException(MsgHospitalizacionSoloIngreso);
        if (cmd.AbrirEpisodioHijo)
        {
            // G1: fail-closed hasta que el USUARIO decida H1; el intento queda auditado.
            await EnTransaccion(async db =>
            {
                audit.Auditar(db, tenant, "urgencias.cerrar_hijo_rechazado", nameof(Episodio), cmd.EpisodioId, null,
                    new { TipoEgreso = cmd.TipoEgreso.ToString(), TipoHijo = cmd.TipoHijo?.ToString(), cmd.UnidadDestinoId }, EpisodiosDb.Tenant(tenant));
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            throw new InvalidOperationException(MsgHijoNoDisponible);
        }
        await EnTransaccion(async db =>
        {
            await CerrarNucleoAsync(db, cmd, tienePermisoSaltarLimpieza, tienePermisoEgresoMenor, null, ct);
            return true;
        }, ct);

        var dto = (await GetAsync(cmd.EpisodioId, ct))!;
        // G2 / D13: despues del commit, en orden de registro; uno que lanza no revierte ni frena a los demas.
        foreach (var l in egresoListeners ?? [])
        {
            try { await l.OnEgresoAsync(dto, cmd, null, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log?.LogWarning(ex, "Listener de egreso {Listener} fallo para el episodio {EpisodioId} (ignorado).", l.GetType().Name, cmd.EpisodioId);
            }
        }
        return dto;
    }

    /// <summary>
    /// Nucleo del egreso de urgencias (Ola 6A) en la transaccion recibida. Lo usan el cierre comun (CerrarAsync, su propia
    /// transaccion y los listeners despues del commit) y el cierre por ingreso a cama (CerrarPorIngresoAsync, transaccion de
    /// quien llama). hijoIngresoCamaId != null = IMP-98: la 8.1 cierra con ese hijo de hospitalizacion abierto.
    /// </summary>
    private async Task CerrarNucleoAsync(IApplicationDbContext db, CerrarUrgenciasCmd cmd, bool tienePermisoSaltarLimpieza,
        bool tienePermisoEgresoMenor, Guid? hijoIngresoCamaId, CancellationToken ct)
    {
        var actor = Actor();
        var ahora = clock.GetUtcNow();
        var fin = (cmd.FechaFin ?? ahora).ToUniversalTime();
        if (fin > ahora.AddMinutes(1)) throw new InvalidOperationException("La hora de egreso no puede ser futura.");
        var dane = Txt(cmd.CertificadoDane);
        if (dane is { Length: > CertificadoDaneMax })
            throw new InvalidOperationException($"El numero del certificado de defuncion admite maximo {CertificadoDaneMax} caracteres.");
        var nota = Txt(cmd.Nota);
        if (nota is { Length: > NotaEgresoMax }) throw new InvalidOperationException($"La nota del egreso admite maximo {NotaEgresoMax} caracteres.");
        var tipo = cmd.TipoEgreso;
        var fugaAbandono = tipo is EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono;

        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
        // G4: la 8.1 decide; aqui solo se traduce a un mensaje legible antes de tocar nada.
        if (e.Estado == EpisodioEstado.Planned)
            throw new InvalidOperationException("Una prealerta no se cierra: cancelala o registra la llegada.");
        if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio ya esta cerrado.");
        if (EpisodioTransicionValidator.ValidarEgreso(e.Tipo, e.Estado, tipo, cmd.DestinoEgreso) is { } errEgreso)
            throw new InvalidOperationException(errEgreso);
        var ingreso = await db.UrgenciasIngresos.FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct);
        if (ingreso?.LlegadaEn is DateTimeOffset llegada && fin < llegada)
            throw new InvalidOperationException("La hora de egreso no puede ser anterior a la llegada.");
        var extra = X.Leer(e.DatosExtraJson);
        var estadoAntes = e.Estado;

        // Q3: codigos activos rechazan el cierre, salvo fuga/abandono (se cancelan con el egreso).
        var codigos = await db.CodigosActivacion.Where(c => c.EpisodioId == e.Id && c.CanceladoEn == null && c.CerradoEn == null).ToListAsync(ct);
        if (codigos.Count > 0 && !fugaAbandono)
        {
            var claves = codigos.Select(c => c.Tipo).Distinct().ToList();
            var nombres = await db.CodigoActivacionTipos.AsNoTracking().Where(t => claves.Contains(t.Codigo)).ToDictionaryAsync(t => t.Codigo, t => t.Nombre, ct);
            throw new InvalidOperationException("Cierra o cancela primero los codigos activos del episodio: "
                + string.Join(", ", claves.Select(k => nombres.GetValueOrDefault(k) ?? k)) + ".");
        }

        // Q4 / D12 a la letra: solo el alta medica exige que no haya HC abierta del episodio.
        var hcAbierta = await db.HistoriasClinicas.AnyAsync(h => h.EpisodioId == e.Id && h.Estado == HistoriaClinicaEstado.Abierta, ct);
        if (tipo == EpisodioTipoEgreso.AltaMedica && hcAbierta)
            throw new InvalidOperationException("Para el alta medica cierra primero la historia clinica abierta del episodio.");

        // D26 / Q7: alta a casa con conducta suicida exige la evaluacion psiquiatrica registrada.
        var suicida = ingreso?.ConductaSuicida == true;
        if (tipo == EpisodioTipoEgreso.AltaMedica && suicida && X.Evaluacion(extra) is null)
            throw new InvalidOperationException("El alta de un paciente con conducta suicida exige la evaluacion psiquiatrica registrada.");

        // G5: fallecimiento.
        string? causaCodigo = null, causaNombre = null;
        if (tipo == EpisodioTipoEgreso.Fallecimiento)
        {
            causaCodigo = Txt(cmd.CausaMuerteCodigo);
            causaNombre = Txt(cmd.CausaMuerteNombre);
            if (causaCodigo is null || causaNombre is null)
                throw new InvalidOperationException("Para el fallecimiento indica la causa basica (CIE-11).");
            if (causaCodigo.Length > CausaCodigoMax || causaNombre.Length > CausaNombreMax)
                throw new InvalidOperationException("La causa basica no es valida.");
            if (cmd.MedicoCertificanteProfesionalId is not Guid cert || !await db.Profesionales.AnyAsync(p => p.Id == cert, ct))
                throw new InvalidOperationException("Para el fallecimiento indica el medico certificante.");
            // Ola 8A (item 12, O1 6B): el certificante debe estar vinculado a la sede del episodio.
            if (!await CertificantesDeSede(db, e.SucursalId).AnyAsync(p => p.Id == cert, ct))
                throw new InvalidOperationException(MsgCertificanteOtraSede);
            // R-fix H-R-7 (Q-RF-1, C-RF-1): y su tipo debe estar entre los certificantes de la politica de la sede
            // (misma regla que la lista; sin tipos configurados nadie certifica).
            var tiposCert = (await politicas.GetAsync(await SedeDelEpisodioAsync(db, e, ct), ct)).CertificantesTipos;
            if (tiposCert.Count == 0) throw new InvalidOperationException(MsgSinTiposCertificantes);
            if (!await db.Profesionales.AnyAsync(p => p.Id == cert && p.TipoProfesionalId != null && tiposCert.Contains(p.TipoProfesionalId.Value), ct))
                throw new InvalidOperationException(MsgCertificanteTipoNoPermitido);
        }
        else if (cmd.CausaSospechosa)
            throw new InvalidOperationException("La causa violenta o sospechosa solo aplica al fallecimiento.");

        // Q6: documentos firmados (consentimiento cerrado de una HC del mismo paciente).
        if (cmd.AutorizacionMenorDocumentoId is Guid docMenor)
            await ValidarDocumentoFirmadoAsync(db, docMenor, e.PacienteId, "La autorizacion del menor", ct);
        if (cmd.DocumentoResponsabilidadId is Guid docResp)
            await ValidarDocumentoFirmadoAsync(db, docResp, e.PacienteId, "El documento de responsabilidad", ct);

        // G6 (D37 a la letra): menor sin acompanante.
        var menor = ingreso?.MenorSinAcompanante == true;
        var avisoMenor = X.TieneAviso(extra, AvisoAutoridadMotivo.MenorSinAcompanante);
        var pendAvisoMenor = false;
        Guid? tokenMenor = null, autorizoMenor = null;
        if (menor && tipo is EpisodioTipoEgreso.AltaMedica or EpisodioTipoEgreso.AltaVoluntaria or EpisodioTipoEgreso.Remision)
        {
            var faltan = new List<string>();
            if (cmd.AutorizacionMenorDocumentoId is null) faltan.Add("el documento de autorizacion firmado");
            if (!tienePermisoEgresoMenor) faltan.Add("un usuario con el permiso urgencias.egreso_menor_autorizar");
            if (!avisoMenor) faltan.Add("el aviso a la autoridad registrado");
            // IMP-152 (D29): si la sede lo exige, tambien el codigo que genera otra persona. Sin el servicio no se cierra.
            var exigeCodigo = (await politicas.GetAsync(await SedeDelEpisodioAsync(db, e, ct), ct)).EgresoMenorExigeCodigo;
            if (exigeCodigo && (string.IsNullOrWhiteSpace(cmd.CodigoAutorizacionMenor) || autorizaciones is null))
                faltan.Add("el codigo de autorizacion generado por otra persona");
            if (faltan.Count > 0)
                throw new InvalidOperationException("El egreso de un menor sin acompanante exige " + string.Join(", ", faltan) + ".");
            if (exigeCodigo)
            {
                var uso = await autorizaciones!.ConsumirParaOperacionAsync(db, cmd.CodigoAutorizacionMenor!, Tenancy.AutorizacionOperaciones.UrgenciasEgresoMenor, e.Id,
                    "Egreso de un menor sin acompanante", actor, null, ct);
                if (!uso.Ok) throw new InvalidOperationException(uso.Mensaje ?? "El codigo de autorizacion no es valido.");
                (tokenMenor, autorizoMenor) = (uso.TokenId, uso.GeneradoPorUsuarioId);
            }
        }
        else if (menor && tipo is EpisodioTipoEgreso.Fallecimiento or EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono && !avisoMenor)
            pendAvisoMenor = true;

        // G8 (D25): la violencia no bloquea; el reporte queda pendiente.
        var pendViolencia = ingreso?.SospechaViolencia == true && !X.TieneAviso(extra, AvisoAutoridadMotivo.Violencia);

        // Q3: fuga/abandono cancela los codigos activos en esta misma transaccion.
        foreach (var c in codigos)
        {
            c.CanceladoEn = ahora;
            c.CanceladoPorUsuarioId = actor;
            c.MotivoCancelacion = MotivoFugaAbandono;
            audit.Auditar(db, tenant, "urgencias.codigo_cancelar", nameof(CodigoActivacion), c.Id, new { Activo = true },
                new { Activo = false, c.CanceladoEn, PorEgreso = true }, tenantId);
        }
        if (codigos.Count > 0)
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, codigos.Select(c => c.Id).ToList(), MotivoFugaAbandono, ct);

        // IMP-133 (Capa 9, D28): el paciente que esperaba cama ya no la necesita; su solicitud se cancela con el egreso.
        if (hijoIngresoCamaId is null)
            foreach (var h in cierreHooks ?? []) await h.AntesDeCerrarAsync(db, e.Id, tipo, ct);

        // 8.1: Finished, FechaFin, TipoEgreso, destino, box a Limpieza (o Disponible con permiso), participantes cerrados.
        // La nota del usuario no viaja a la auditoria de la 8.1 (G16): queda en DatosExtraJson.egreso.nota.
        // R-fix D50 (IMP-100): el fallecimiento conserva el box ocupado hasta la entrega del cuerpo (la 8.1 valida el egreso).
        var cierre81 = new CerrarEpisodioCmd(e.Id, tipo, Txt(cmd.DestinoEgreso), fin, "Egreso de urgencias", cmd.SaltarLimpieza,
            ConservarUbicacion: tipo == EpisodioTipoEgreso.Fallecimiento);
        if (hijoIngresoCamaId is Guid hijoCama) await episodios.CerrarPorIngresoCamaAsync(db, cierre81, hijoCama, ct);   // IMP-98
        else await episodios.CerrarAsync(db, cierre81, tienePermisoSaltarLimpieza, ct);

        var reevaluaciones = 0;
        foreach (var r in await db.ReevaluacionesProgramadas.Where(x => x.EpisodioId == e.Id && x.Estado == ReevaluacionEstado.Pendiente).ToListAsync(ct))
        {
            r.Estado = ReevaluacionEstado.Cancelada;
            r.CanceladaMotivo = MotivoCerrado;
            reevaluaciones++;
        }

        // G9 (D31): NN cerrado sin identificar; el paciente provisional sigue activo (no aplica la limpieza P8).
        if (e.EsNn && e.NnReconciliadoEn is null)
            await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, MotivoNnSinIdentificar, ct, UrgenciasAlertaTipos.NnProlongado);

        // G12: se cierran las alertas del episodio menos las que deben sobrevivir al cierre. Antes se guarda lo cerrado
        // arriba (codigos, NN): la consulta va a la base y, sin guardar, las volveria a cerrar con otro motivo.
        await db.SaveChangesAsync(ct);
        // G13 defensivo: una reserva D29 solo existe en Planned (que no cierra) y la 8.1 cierra la ubicacion abierta;
        // si aun quedara una, se revierte todo antes que dejar el box reservado a un episodio cerrado.
        if (await ReservaAbiertaAsync(db, e.Id, ct) is not null)
            throw new InvalidOperationException("El episodio tiene una reserva de box abierta: liberala antes de cerrar.");
        var sobreviven = new HashSet<string>(UrgenciasEgresoAlertaTipos.PosterioresAlCierre);
        if (pendAvisoMenor) sobreviven.Add(UrgenciasAlertaTipos.MenorSinAcompanante);
        if (pendViolencia) sobreviven.Add(UrgenciasAlertaTipos.NotificacionObligatoria);
        var vivas = await db.AlertasClinicas.Where(a => a.EpisodioId == e.Id && a.Modulo == AlertaModulo.Urgencias && a.Estado != AlertaEstado.Cerrada)
            .Select(a => a.Tipo).Distinct().ToListAsync(ct);
        var cerrar = vivas.Where(t => !sobreviven.Contains(t)).ToList();
        var alertasCerradas = cerrar.Count == 0 ? 0 : await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, MotivoCerrado, ct, [.. cerrar]);

        // Ola 8D (U9): rol destino por sede para las alertas con destino (null = alerta de la unidad, como antes).
        var politicaSede = await politicas.GetAsync(await SedeDelEpisodioAsync(db, e, ct), ct);
        var aTrabajoSocial = await UrgenciasAlertas.DestinoAsync(db, politicaSede, UrgenciasAlertaPara.TrabajoSocial, log, ct);
        var aPsiquiatria = await UrgenciasAlertas.DestinoAsync(db, politicaSede, UrgenciasAlertaPara.Psiquiatria, log, ct);
        var aCalidad = await UrgenciasAlertas.DestinoAsync(db, politicaSede, UrgenciasAlertaPara.Calidad, log, ct);

        if (pendAvisoMenor)
            await AlertaPendienteAsync(db, e, UrgenciasAlertaTipos.MenorSinAcompanante, AlertaSeveridad.Advertencia,
                $"Menor sin acompanante - {e.Numero}", "Registrar el aviso a la autoridad del egreso.",
                new { para = UrgenciasAlertaPara.TrabajoSocial, avisoPendiente = true }, ct, aTrabajoSocial);
        if (pendViolencia)
            await AlertaPendienteAsync(db, e, UrgenciasAlertaTipos.NotificacionObligatoria, AlertaSeveridad.Advertencia,
                UrgenciasAlertas.TituloNotificacion, UrgenciasAlertas.TituloNotificacion,
                new { causa = UrgenciasAlertas.Causa(ingreso!), para = UrgenciasAlertaPara.Calidad, reportePendiente = true }, ct, aCalidad);

        // G5 / G7: alertas de unidad creadas por el cierre (titulos neutros; la causa solo en el payload, D33).
        if (tipo == EpisodioTipoEgreso.Fallecimiento && cmd.CausaSospechosa)
            await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasEgresoAlertaTipos.CausaSospechosa, AlertaSeveridad.Critica,
                $"No liberar el cuerpo sin autorizacion judicial - {e.Numero}", "Cadena de custodia y aviso a Medicina Legal.", e,
                payload: new { para = UrgenciasAlertaPara.Calidad }, destino: aCalidad), ct);
        if (suicida && tipo is EpisodioTipoEgreso.AltaVoluntaria or EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono)
        {
            await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasEgresoAlertaTipos.SaludMental, AlertaSeveridad.Critica,
                $"Seguimiento inmediato tras salida no prevista - {e.Numero}", "Aviso inmediato a Psiquiatria / salud mental.", e,
                payload: new { para = UrgenciasAlertaPara.Psiquiatria, causa = "conducta_suicida", tipoEgreso = tipo.ToString() },
                destino: aPsiquiatria), ct);
            await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasEgresoAlertaTipos.TrabajoSocial, AlertaSeveridad.Critica,
                $"Seguimiento inmediato tras salida no prevista - {e.Numero}", "Aviso inmediato a Trabajo Social.", e,
                payload: new { para = UrgenciasAlertaPara.TrabajoSocial, causa = "conducta_suicida", tipoEgreso = tipo.ToString() },
                destino: aTrabajoSocial), ct);
        }

        // G15: datos sin columna.
        var egreso = new JsonObject
        {
            ["cerradoPor"] = actor.ToString(),
            ["nota"] = nota,
            ["autorizacionMenorDocumentoId"] = cmd.AutorizacionMenorDocumentoId?.ToString(),
            ["autorizacionMenorTokenId"] = tokenMenor?.ToString(),
            ["documentoResponsabilidadId"] = cmd.DocumentoResponsabilidadId?.ToString(),
        };
        var merge = new List<(string, JsonNode?)> { (X.Egreso, egreso) };
        var fallecidoAlLlegar = tipo == EpisodioTipoEgreso.Fallecimiento && estadoAntes == EpisodioEstado.Arrived;
        if (tipo == EpisodioTipoEgreso.Fallecimiento)
            merge.Add((X.Fallecimiento, new JsonObject
            {
                ["causaCodigo"] = causaCodigo,
                ["causaNombre"] = causaNombre,
                ["certificanteProfesionalId"] = cmd.MedicoCertificanteProfesionalId!.Value.ToString(),
                ["certificadoDane"] = dane,
                ["causaSospechosa"] = cmd.CausaSospechosa,
                ["fallecidoAlLlegar"] = fallecidoAlLlegar,
            }));
        if (pendAvisoMenor || pendViolencia)
            merge.Add((X.Pendientes, new JsonObject { [X.PendAvisoMenor] = pendAvisoMenor, [X.PendReporteViolencia] = pendViolencia }));
        await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge([.. merge])), ct);

        audit.Auditar(db, tenant, "urgencias.cerrar", nameof(Episodio), e.Id, new { Estado = estadoAntes.ToString() },
            new { Estado = nameof(EpisodioEstado.Finished), TipoEgreso = tipo.ToString(), FechaFin = fin, CodigosCancelados = codigos.Count,
                ReevaluacionesCanceladas = reevaluaciones, AlertasCerradas = alertasCerradas, PendienteAvisoMenor = pendAvisoMenor,
                PendienteReporteViolencia = pendViolencia, HcAbierta = hcAbierta, cmd.SaltarLimpieza, e.EsNn,
                DocumentoResponsabilidad = cmd.DocumentoResponsabilidadId is not null }, tenantId);
        if (hijoIngresoCamaId is Guid hijoAud)
            audit.Auditar(db, tenant, "urgencias.cerrar_ingreso_cama", nameof(Episodio), e.Id, null, new { EpisodioHijoId = hijoAud }, tenantId);
        if (tipo == EpisodioTipoEgreso.Fallecimiento)
            audit.Auditar(db, tenant, "urgencias.cerrar_fallecimiento", nameof(Episodio), e.Id, null,
                new { CausaCodigo = causaCodigo, CertificanteProfesionalId = cmd.MedicoCertificanteProfesionalId, FallecidoAlLlegar = fallecidoAlLlegar,
                    cmd.CausaSospechosa, CertificadoDaneRegistrado = dane is not null }, tenantId);
        if (menor && cmd.AutorizacionMenorDocumentoId is Guid autorizado)
            audit.Auditar(db, tenant, "urgencias.egreso_menor_autorizar", nameof(Episodio), e.Id, null,
                new { DocumentoId = autorizado, AvisoRegistrado = avisoMenor, TipoEgreso = tipo.ToString(), AutorizacionTokenId = tokenMenor, AutorizoUsuarioId = autorizoMenor }, tenantId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// D21 / IMP-98 (cierre de la Ola 8, C1): cierre de urgencias por ingreso a cama. Lo llama la capa que ingresa al paciente
    /// (Capa 9) dentro de SU transaccion: egreso Hospitalizacion, destino = numero del episodio hijo, box a Limpieza, codigos
    /// activos rechazan, alertas y reevaluaciones como en el egreso comun. El hijo de hospitalizacion queda abierto. Sin
    /// listeners D13 (el commit es de quien llama). Sin UI en la Ola 8: Capa 9 no existe.
    /// </summary>
    public async Task CerrarPorIngresoAsync(IApplicationDbContext db, Guid episodioId, Guid episodioHijoId, DateTimeOffset? fin, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var destino = await db.Episodios.AsNoTracking().Where(h => h.Id == episodioHijoId).Select(h => h.Numero).FirstOrDefaultAsync(ct);
        var cmd = new CerrarUrgenciasCmd(episodioId, EpisodioTipoEgreso.Hospitalizacion, destino, fin, null, false, null, null);
        await CerrarNucleoAsync(db, cmd, false, false, episodioHijoId, ct);
    }

    public async Task ReabrirPorIngresoAnuladoAsync(IApplicationDbContext db, Guid episodioId, Guid episodioHijoId, string motivo, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
        var cerradoEn = e.FechaFin;
        await episodios.ReabrirPorIngresoAnuladoAsync(db, new ReabrirEpisodioCmd(e.Id, motivo), episodioHijoId, ct);
        // Los datos del egreso ya no valen; quedan en la auditoria de urgencias.cerrar.
        await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.Egreso, null), (X.Pendientes, null))), ct);
        // El cierre termino la participacion del tratante: sigue siendo su paciente.
        var tratante = await db.EpisodioParticipantes.AsNoTracking().Where(p => p.EpisodioId == e.Id && p.Rol == ParticipanteRol.MedicoTratante)
            .OrderByDescending(p => p.Hasta == cerradoEn).ThenByDescending(p => p.Desde).Select(p => (Guid?)p.ProfesionalId).FirstOrDefaultAsync(ct);
        if (tratante is Guid profesional)
            await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, profesional, ParticipanteRol.MedicoTratante, clock.GetUtcNow()), ct);
        // Si la sede reevalua en atencion, la que cancelo el cierre vuelve a estar pendiente.
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        if (politica.SeguirReevaluandoEnAtencion
            && await db.ReevaluacionesProgramadas.Where(r => r.EpisodioId == e.Id && r.Estado == ReevaluacionEstado.Cancelada && r.CanceladaMotivo == MotivoCerrado)
                .OrderByDescending(r => r.VenceEn).FirstOrDefaultAsync(ct) is { } reevaluacion)
            (reevaluacion.Estado, reevaluacion.CanceladaMotivo) = (ReevaluacionEstado.Pendiente, null);
        // Los avisos que dejo el cierre (historia abierta, documentos) no aplican con el paciente de nuevo en atencion.
        await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Ingreso a cama anulado", ct);
        if (await db.UrgenciasIngresos.AsNoTracking().FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct) is { } ingreso)
            await UrgenciasAlertas.SincronizarIngresoAsync(alertas, db, e, ingreso, ct);
        await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.IngresoAnulado, AlertaSeveridad.Critica,
            $"Paciente sin box por ingreso anulado - {e.Numero}", "Se anulo su ingreso a hospitalizacion: ubicalo en un box. El motivo queda en la auditoria.", e), ct);
        audit.Auditar(db, tenant, "urgencias.reabrir_ingreso_anulado", nameof(Episodio), e.Id, new { Estado = nameof(EpisodioEstado.Finished) },
            new { Estado = nameof(EpisodioEstado.InProgress), EpisodioHijoId = episodioHijoId, MedicoTratanteId = tratante }, EpisodiosDb.Tenant(tenant), motivo);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Q6: HistoriaClinicaDocumento Tipo CONSENTIMIENTO, Estado Cerrada, de una HC del mismo paciente.</summary>
    internal static async Task ValidarDocumentoFirmadoAsync(IApplicationDbContext db, Guid documentoId, Guid pacienteId, string que, CancellationToken ct)
    {
        var ok = await (from d in db.HistoriaClinicaDocumentos.AsNoTracking()
                        join h in db.HistoriasClinicas.AsNoTracking() on d.HistoriaClinicaId equals h.Id
                        where d.Id == documentoId && h.PacienteId == pacienteId && d.Tipo == "CONSENTIMIENTO" && d.Estado == HistoriaClinicaEstado.Cerrada
                        select d.Id).AnyAsync(ct);
        if (!ok) throw new InvalidOperationException($"{que} debe ser un consentimiento cerrado de una historia clinica del paciente.");
    }

    /// <summary>
    /// Deja viva la alerta pendiente del cierre (la crea si no existe) y marca su destino en el payload. Ola 8D (U9): si la
    /// alerta ya existia (nacio con el ingreso), la Capa 20 no permite cambiar DestinatarioRol: el rol queda en el payload.
    /// </summary>
    private async Task AlertaPendienteAsync(IApplicationDbContext db, Episodio e, string tipo, AlertaSeveridad severidad, string titulo, string detalle,
        object payload, CancellationToken ct, UrgenciasAlertas.DestinoAlerta? destino = null)
    {
        var cmd = UrgenciasAlertas.Cmd(tipo, severidad, titulo, detalle, e, payload: payload, destino: destino);
        var r = await alertas.CrearSiNoExisteAsync(db, cmd, ct);
        if (!r.Creada) await alertas.ActualizarPayloadAsync(db, r.AlertaId, cmd.PayloadJson, ct);
    }

    // ---------- aviso a la autoridad (Q8: D37 y D25) ----------

    public async Task<UrgenciasEpisodioDto> RegistrarAvisoAutoridadAsync(RegistrarAvisoAutoridadCmd cmd, bool tienePermiso, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermiso) throw new InvalidOperationException("Registrar el aviso a la autoridad requiere el permiso urgencias.ver_casos_sensibles.");
        var canal = Txt(cmd.Canal);
        var radicado = Txt(cmd.Radicado);
        if (canal is null) throw new InvalidOperationException("Indica el canal del aviso (llamada, oficio, plataforma...).");
        if (radicado is null) throw new InvalidOperationException("Indica el radicado o numero del aviso.");
        if (canal.Length > CanalMax || radicado.Length > RadicadoMax)
            throw new InvalidOperationException($"El canal admite maximo {CanalMax} caracteres y el radicado {RadicadoMax}.");
        var nota = Txt(cmd.Nota);
        if (nota is { Length: > NotaCortaMax }) throw new InvalidOperationException($"La nota admite maximo {NotaCortaMax} caracteres.");
        var actor = Actor();
        var ahora = clock.GetUtcNow();
        var hora = cmd.Hora.ToUniversalTime();
        if (hora > ahora.AddMinutes(1)) throw new InvalidOperationException("La hora del aviso no puede ser futura.");

        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            if (e.Estado == EpisodioEstado.Planned) throw new InvalidOperationException("Registra la llegada antes del aviso a la autoridad.");
            var i = await db.UrgenciasIngresos.FirstOrDefaultAsync(x => x.EpisodioId == e.Id, ct)
                ?? throw new InvalidOperationException("El episodio no tiene datos de ingreso.");
            if (hora < (i.LlegadaEn ?? e.FechaInicio)) throw new InvalidOperationException("La hora del aviso no puede ser anterior a la llegada.");
            if (cmd.Motivo == AvisoAutoridadMotivo.MenorSinAcompanante && !i.MenorSinAcompanante)
                throw new InvalidOperationException("El episodio no tiene la marca de menor sin acompanante.");
            if (cmd.Motivo == AvisoAutoridadMotivo.Violencia && !i.SospechaViolencia)
                throw new InvalidOperationException("El episodio no tiene la marca de sospecha de violencia.");
            var terminal = EpisodioTransicionValidator.EsTerminal(e.Estado);
            var extra = X.Leer(e.DatosExtraJson);
            var avisos = extra[X.AvisosAutoridad] is JsonArray actuales ? (JsonArray)actuales.DeepClone() : [];
            avisos.Add(new JsonObject
            {
                ["motivo"] = cmd.Motivo.ToString(),
                ["canal"] = canal,
                ["radicado"] = radicado,
                ["hora"] = X.Iso(hora),
                ["nota"] = nota,
                ["porUsuarioId"] = actor.ToString(),
                ["registradoEn"] = X.Iso(ahora),
            });
            var merge = new List<(string, JsonNode?)> { (X.AvisosAutoridad, avisos) };
            if (extra[X.Pendientes] is JsonObject pend)
            {
                var p = (JsonObject)pend.DeepClone();
                p[cmd.Motivo == AvisoAutoridadMotivo.MenorSinAcompanante ? X.PendAvisoMenor : X.PendReporteViolencia] = false;
                merge.Add((X.Pendientes, p));
            }
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge([.. merge])), ct);
            if (cmd.Motivo == AvisoAutoridadMotivo.MenorSinAcompanante)
                await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Aviso a la autoridad registrado", ct, UrgenciasAlertaTipos.MenorSinAcompanante);
            else if (terminal || !i.ConductaSuicida)
                // Con el episodio abierto y conducta suicida, la notificacion sigue por esa causa (se cierra con el egreso).
                await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Reporte a la autoridad registrado", ct, UrgenciasAlertaTipos.NotificacionObligatoria);
            audit.Auditar(db, tenant, "urgencias.aviso_autoridad", nameof(Episodio), e.Id, null,
                new { Motivo = cmd.Motivo.ToString(), Hora = hora, EpisodioCerrado = terminal }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    // ---------- fallecimiento: comunicacion a la familia (R-fix R07.5) y entrega del cuerpo (R-fix D50) ----------

    public const string MsgSoloFallecimiento = "Solo aplica a un episodio cerrado por fallecimiento.";
    public const string MsgEntregaYaRegistrada = "La entrega del cuerpo ya esta registrada.";
    public const string MsgEntregaSinAutorizacion =
        "La causa es violenta o sospechosa: indica la autorizacion judicial (numero u oficio) para entregar el cuerpo.";
    public const string MotivoCuerpoEntregado = "Cuerpo entregado con autorizacion judicial";
    private const int PersonaMax = 150;
    private const int ParentescoMax = 50;
    private const int DocumentoMax = 30;
    private const int AutorizacionMax = 100;

    public async Task<IReadOnlyDictionary<Guid, string>> NombresAcuseAlertasAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var ids = await db.AlertasClinicas.AsNoTracking().Where(a => a.EpisodioId == episodioId && a.AcusadaPorUsuarioId != null)
            .Select(a => a.AcusadaPorUsuarioId).Distinct().ToListAsync(ct);
        return await UrgenciasNombres.UsuariosAsync(db, ids, ct);
    }

    public async Task<IReadOnlyList<Visal.Application.Tenancy.ProfesionalDto>> ListarProfesionalesSedeAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
        var lista = await CertificantesDeSede(db, e.SucursalId).AsNoTracking()
            .Select(p => new Visal.Application.Tenancy.ProfesionalDto(p.Id, p.NumeroDocumento, p.NombreCompleto,
                p.TipoProfesional == null ? null : p.TipoProfesional.Nombre, p.Ciudad, p.RegistroMedico))
            .ToListAsync(ct);
        return lista.OrderBy(p => p.NombreCompleto, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Episodio cerrado por fallecimiento con su objeto "fallecimiento" (copia editable) y la hora del fallecimiento.</summary>
    private static (JsonObject Extra, JsonObject Fallecimiento, DateTimeOffset FallecidoEn) Fallecido(Episodio e)
    {
        if (e.Estado != EpisodioEstado.Finished || e.TipoEgreso != EpisodioTipoEgreso.Fallecimiento || e.FechaFin is not DateTimeOffset fin)
            throw new InvalidOperationException(MsgSoloFallecimiento);
        var extra = X.Leer(e.DatosExtraJson);
        if (extra[X.Fallecimiento] is not JsonObject fo) throw new InvalidOperationException(MsgSoloFallecimiento);
        return (extra, (JsonObject)fo.DeepClone(), fin);
    }

    private static DateTimeOffset HoraTrasFallecimiento(DateTimeOffset hora, DateTimeOffset fallecidoEn, DateTimeOffset ahora, string que)
    {
        var h = hora.ToUniversalTime();
        if (h > ahora.AddMinutes(1)) throw new InvalidOperationException($"La hora de {que} no puede ser futura.");
        // S1-fix O-S1-4: la caja de la pantalla (datetime-local) no tiene segundos; la comparacion es al minuto. El mismo minuto
        // del fallecimiento se acepta y se guarda con la hora del fallecimiento (nunca segundos antes); el minuto anterior se rechaza.
        var f = fallecidoEn.ToUniversalTime();
        var minutoFallecimiento = new DateTimeOffset(f.Year, f.Month, f.Day, f.Hour, f.Minute, 0, TimeSpan.Zero);
        if (h < minutoFallecimiento) throw new InvalidOperationException($"La hora de {que} no puede ser anterior a la hora del fallecimiento.");
        return h < f ? f : h;
    }

    private static string Requerido(string? valor, int max, string campo)
    {
        var v = Txt(valor) ?? throw new InvalidOperationException($"Indica {campo}.");
        if (v.Length > max) throw new InvalidOperationException($"{char.ToUpperInvariant(campo[0])}{campo[1..]} admite maximo {max} caracteres.");
        return v;
    }

    public async Task<UrgenciasEpisodioDto> RegistrarComunicacionFamiliaAsync(RegistrarComunicacionFamiliaCmd cmd, bool tienePermisoAtender,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoAtender) throw new InvalidOperationException("Registrar la comunicacion a la familia requiere el permiso urgencias.atender.");
        var receptor = Requerido(cmd.ReceptorNombre, PersonaMax, "quien recibe la comunicacion");
        var parentesco = Requerido(cmd.ReceptorParentesco, ParentescoMax, "el parentesco de quien recibe");
        var nota = Txt(cmd.Nota);
        if (nota is { Length: > NotaCortaMax }) throw new InvalidOperationException($"La nota admite maximo {NotaCortaMax} caracteres.");
        var actor = Actor();
        var ahora = clock.GetUtcNow();
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            var (_, fo, fallecidoEn) = Fallecido(e);
            var hora = HoraTrasFallecimiento(cmd.Hora, fallecidoEn, ahora, "la comunicacion");
            if (cmd.ComunicadoPorProfesionalId == Guid.Empty
                || !await CertificantesDeSede(db, e.SucursalId).AnyAsync(p => p.Id == cmd.ComunicadoPorProfesionalId, ct))
                throw new InvalidOperationException("Indica el profesional que comunico (vinculado a la sede del episodio).");
            // Correccion: el nuevo registro reemplaza al anterior; la auditoria guarda el anterior sin el nombre del receptor (C-RF-6).
            var anterior = fo[X.ComunicacionFamilia] is JsonObject prev
                ? new { Hora = X.D(prev["hora"]), ReceptorParentesco = X.S(prev["receptorParentesco"]), ComunicadoPorProfesionalId = X.G(prev["comunicadoPorProfesionalId"]) }
                : null;
            fo[X.ComunicacionFamilia] = new JsonObject
            {
                ["hora"] = X.Iso(hora),
                ["receptorNombre"] = receptor,
                ["receptorParentesco"] = parentesco,
                ["comunicadoPorProfesionalId"] = cmd.ComunicadoPorProfesionalId.ToString(),
                ["nota"] = nota,
                ["registradoPor"] = actor.ToString(),
                ["registradoEn"] = X.Iso(ahora),
            };
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.Fallecimiento, fo))), ct);
            audit.Auditar(db, tenant, "urgencias.comunicacion_familia", nameof(Episodio), e.Id, anterior,
                new { Hora = (DateTimeOffset?)hora, ReceptorParentesco = parentesco, ComunicadoPorProfesionalId = (Guid?)cmd.ComunicadoPorProfesionalId,
                    Correccion = anterior is not null }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    public async Task<UrgenciasEpisodioDto> RegistrarEntregaCuerpoAsync(RegistrarEntregaCuerpoCmd cmd, bool tienePermisoAtender, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoAtender) throw new InvalidOperationException("Registrar la entrega del cuerpo requiere el permiso urgencias.atender.");
        var recibe = Requerido(cmd.RecibeNombre, PersonaMax, "quien recibe el cuerpo");
        if (!Enum.IsDefined(cmd.RecibeCalidad)) throw new InvalidOperationException("Indica la calidad de quien recibe el cuerpo.");
        var documento = Txt(cmd.RecibeDocumento);
        if (documento is { Length: > DocumentoMax }) throw new InvalidOperationException($"El documento de quien recibe admite maximo {DocumentoMax} caracteres.");
        var autorizacion = Txt(cmd.AutorizacionJudicial);
        if (autorizacion is { Length: > AutorizacionMax })
            throw new InvalidOperationException($"La autorizacion judicial admite maximo {AutorizacionMax} caracteres.");
        var nota = Txt(cmd.Nota);
        if (nota is { Length: > NotaCortaMax }) throw new InvalidOperationException($"La nota admite maximo {NotaCortaMax} caracteres.");
        var actor = Actor();
        var ahora = clock.GetUtcNow();
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            var (_, fo, fallecidoEn) = Fallecido(e);
            if (fo[X.EntregaCuerpo] is JsonObject) throw new InvalidOperationException(MsgEntregaYaRegistrada);
            var hora = HoraTrasFallecimiento(cmd.Hora, fallecidoEn, ahora, "la entrega");
            var sospechosa = X.B(fo["causaSospechosa"]);
            if (sospechosa && autorizacion is null) throw new InvalidOperationException(MsgEntregaSinAutorizacion);
            fo[X.EntregaCuerpo] = new JsonObject
            {
                ["hora"] = X.Iso(hora),
                ["recibeNombre"] = recibe,
                ["recibeDocumento"] = documento,
                ["recibeCalidad"] = cmd.RecibeCalidad.ToString(),
                ["autorizacionJudicial"] = autorizacion,
                ["nota"] = nota,
                ["registradoPor"] = actor.ToString(),
                ["registradoEn"] = X.Iso(ahora),
            };
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.Fallecimiento, fo))), ct);
            // D50 (IMP-100): el box retenido desde el cierre pasa a Limpieza con la 8.1 (sin box no hay nada que liberar).
            var box = await db.EpisodioUbicaciones.Where(u => u.EpisodioId == e.Id && u.Hasta == null && !u.EsReserva)
                .Select(u => (Guid?)u.LocationId).FirstOrDefaultAsync(ct);
            if (box is not null)
                await ubicaciones.LiberarAsync(db, new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Egreso, "Entrega del cuerpo", false), false, ct);
            // Q-RF-5 (a): con la autorizacion judicial se cierra la alerta "No liberar el cuerpo sin autorizacion judicial".
            var alertaCerrada = autorizacion is not null
                && await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, MotivoCuerpoEntregado, ct, UrgenciasEgresoAlertaTipos.CausaSospechosa) > 0;
            // C-RF-6: sin nombre ni documento de quien recibe.
            audit.Auditar(db, tenant, "urgencias.entrega_cuerpo", nameof(Episodio), e.Id, null,
                new { Hora = hora, RecibeCalidad = cmd.RecibeCalidad.ToString(), ConAutorizacionJudicial = autorizacion is not null, BoxLiberado = box,
                    AlertaCausaSospechosaCerrada = alertaCerrada }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    // ---------- evaluacion psiquiatrica (Q7, D26) ----------

    public async Task<UrgenciasEpisodioDto> RegistrarEvaluacionPsiquiatricaAsync(Guid episodioId, Guid? historiaClinicaId, string? nota,
        bool tienePermisoAtender, bool tienePermisoCasosSensibles, CancellationToken ct = default)
    {
        if (!tienePermisoAtender || !tienePermisoCasosSensibles)
            throw new InvalidOperationException("Registrar la evaluacion psiquiatrica requiere los permisos urgencias.atender y urgencias.ver_casos_sensibles.");
        var n = Txt(nota);
        if (n is { Length: > NotaCortaMax }) throw new InvalidOperationException($"La nota admite maximo {NotaCortaMax} caracteres.");
        var actor = Actor();
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio esta cerrado.");
            if (e.Estado == EpisodioEstado.Planned) throw new InvalidOperationException("Registra la llegada antes de la evaluacion.");
            var i = await db.UrgenciasIngresos.AsNoTracking().FirstOrDefaultAsync(x => x.EpisodioId == e.Id, ct);
            if (i?.ConductaSuicida != true) throw new InvalidOperationException("El episodio no tiene la marca de conducta suicida.");
            if (historiaClinicaId is Guid hc && !await db.HistoriasClinicas.AnyAsync(h => h.Id == hc && h.PacienteId == e.PacienteId, ct))
                throw new InvalidOperationException("La historia clinica no es del paciente del episodio.");
            var eval = new JsonObject
            {
                ["en"] = X.Iso(clock.GetUtcNow()),
                ["porUsuarioId"] = actor.ToString(),
                ["historiaClinicaId"] = historiaClinicaId?.ToString(),
                ["nota"] = n,
            };
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.EvaluacionPsiquiatrica, eval))), ct);
            audit.Auditar(db, tenant, "urgencias.evaluacion_psiquiatrica", nameof(Episodio), e.Id, null, new { HistoriaClinicaId = historiaClinicaId }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    // ---------- reconsulta (Q10, G11, D41) ----------

    /// <summary>
    /// En la transaccion de la llegada: si el paciente identificado tiene un episodio de urgencias Finished en las 72 h
    /// previas (cualquier sede del tenant; los cancelados no cuentan), guarda reconsultaDe y crea la alerta Info al
    /// usuario que cerro el anterior (si sigue activo; si no, alerta de la unidad). Idempotente por ReferenciaId.
    /// Ola 8A (O4 de la 6A): un NN ya reconciliado tiene paciente real y tambien cruza (lo llama la confirmacion).
    /// </summary>
    private async Task DetectarReconsultaAsync(IApplicationDbContext db, Episodio e, DateTimeOffset llegadaEn, CancellationToken ct)
    {
        if (e.EsNn && e.NnReconciliadoEn is null) return;
        var desde = llegadaEn.AddHours(-72);
        var previo = await db.Episodios.AsNoTracking()
            .Where(x => x.Tipo == EpisodioTipo.Urgencias && x.PacienteId == e.PacienteId && x.Id != e.Id && x.Activo
                && x.Estado == EpisodioEstado.Finished && x.FechaFin != null && x.FechaFin >= desde && x.FechaFin <= llegadaEn)
            .OrderByDescending(x => x.FechaFin)
            .Select(x => new { x.Id, x.Numero, x.FechaFin, x.SucursalId, x.DatosExtraJson }).FirstOrDefaultAsync(ct);
        if (previo is null) return;
        var r = new JsonObject
        {
            ["episodioId"] = previo.Id.ToString(),
            ["numero"] = previo.Numero,
            ["cerradoEn"] = X.Iso(previo.FechaFin!.Value),
            ["sucursalId"] = previo.SucursalId.ToString(),
        };
        await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.ReconsultaDe, r))), ct);
        Guid? destinatario = null;
        if (X.CerradoPor(previo.DatosExtraJson) is Guid cerro
            && await db.TenantUsers.AnyAsync(t => t.PlatformUserId == cerro && t.Status == PlatformUserStatus.Active, ct))
            destinatario = cerro;
        await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Urgencias, UrgenciasEgresoAlertaTipos.Reconsulta, AlertaSeveridad.Info,
            $"Reconsulta en menos de 72 h - {e.Numero}", $"El paciente vuelve a consultar; episodio anterior {previo.Numero}.",
            e.Id, e.PacienteId, e.UnidadActualId, e.Id, nameof(Episodio),
            JsonSerializer.Serialize(new { episodioAnteriorId = previo.Id, numeroAnterior = previo.Numero }), null, destinatario), ct);
        audit.Auditar(db, tenant, "urgencias.reconsulta_detectada", nameof(Episodio), e.Id, null,
            new { EpisodioAnteriorId = previo.Id, AlertaAlMedico = destinatario is not null }, EpisodiosDb.Tenant(tenant));
    }

    public async Task<UrgenciasEpisodioDto> MarcarReconsultaMismaCausaAsync(Guid episodioId, bool mismaCausa, string nota, bool tienePermisoAtender,
        CancellationToken ct = default)
    {
        if (!tienePermisoAtender) throw new InvalidOperationException("Marcar la reconsulta requiere el permiso urgencias.atender.");
        var n = Obligatorio(nota, NotaMin, "marcar la reconsulta");
        if (n.Length > NotaCortaMax) throw new InvalidOperationException($"La nota admite maximo {NotaCortaMax} caracteres.");
        var actor = Actor();
        await EnTransaccion(async db =>
        {
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (X.Leer(e.DatosExtraJson)[X.ReconsultaDe] is not JsonObject actual)
                throw new InvalidOperationException("El episodio no es una reconsulta de menos de 72 horas.");
            var r = (JsonObject)actual.DeepClone();
            r["mismaCausa"] = mismaCausa;
            r["mismaCausaNota"] = n;
            r["mismaCausaPor"] = actor.ToString();
            r["mismaCausaEn"] = X.Iso(clock.GetUtcNow());
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, X.Merge((X.ReconsultaDe, r))), ct);
            audit.Auditar(db, tenant, "urgencias.reconsulta_misma_causa", nameof(Episodio), e.Id, null, new { MismaCausa = mismaCausa },
                EpisodiosDb.Tenant(tenant));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    // ---------- consultas para la UI (Ola 6B) ----------

    public async Task<IReadOnlyList<UrgenciasDocumentoFirmadoDto>> ListarDocumentosFirmadosAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
        // Mismo criterio que ValidarDocumentoFirmadoAsync (Q6): consentimiento cerrado de una HC del paciente.
        return await (from d in db.HistoriaClinicaDocumentos.AsNoTracking()
                      join h in db.HistoriasClinicas.AsNoTracking() on d.HistoriaClinicaId equals h.Id
                      join f in db.FormDefinitions.AsNoTracking() on d.FormDefinitionId equals f.Id into fs
                      from f in fs.DefaultIfEmpty()
                      where h.PacienteId == e.PacienteId && d.Tipo == "CONSENTIMIENTO" && d.Estado == HistoriaClinicaEstado.Cerrada
                      orderby d.FechaCierre descending
                      select new UrgenciasDocumentoFirmadoDto(d.Id, d.Consecutivo, f == null ? "Consentimiento" : f.Nombre, d.FechaCierre, h.EpisodioId == e.Id))
            .Take(50).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Visal.Application.Tenancy.ProfesionalDto>> ListarCertificantesAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
        // R-fix H-R-7 (Q-RF-1): solo los tipos certificantes de la politica de la sede; sin tipos, lista vacia (la UI avisa).
        var tipos = (await politicas.GetAsync(await SedeDelEpisodioAsync(db, e, ct), ct)).CertificantesTipos;
        if (tipos.Count == 0) return [];
        var lista = await CertificantesDeSede(db, e.SucursalId).AsNoTracking()
            .Where(p => p.TipoProfesionalId != null && tipos.Contains(p.TipoProfesionalId.Value))
            .Select(p => new Visal.Application.Tenancy.ProfesionalDto(p.Id, p.NumeroDocumento, p.NombreCompleto,
                p.TipoProfesional == null ? null : p.TipoProfesional.Nombre, p.Ciudad, p.RegistroMedico))
            .ToListAsync(ct);
        return lista.OrderBy(p => p.NombreCompleto, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Ola 8A (item 12, O1 6B, criterio propio): profesionales vinculados a la sede (ProfesionalAgencia.Agencia = nombre
    /// de la sede, sin distinguir mayusculas ni espacios; es el vinculo que ya usa Profesionales > Sedes). El perfil lo
    /// filtran la lista y el cierre con los tipos certificantes de la politica (R-fix H-R-7).
    /// </summary>
    private static IQueryable<Profesional> CertificantesDeSede(IApplicationDbContext db, Guid sucursalId) =>
        db.Profesionales.Where(p => db.ProfesionalAgencias.Any(a => a.ProfesionalId == p.Id
            && db.Sucursales.Any(s => s.Id == sucursalId && a.Agencia.Trim().ToUpper() == s.Nombre.Trim().ToUpper())));

    public async Task<IReadOnlyList<UrgenciasBoxObservacionDto>> ListarBoxesObservacionAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
        var unidades = await UrgenciasTableroService.UnidadesObservacionAsync(db, e.SucursalId, ct);
        var lista = new List<UrgenciasBoxObservacionDto>();
        foreach (var u in unidades)
            foreach (var b in await UrgenciasTableroService.OcupablesDeUnidadAsync(db, u.Id, ct))
                lista.Add(new UrgenciasBoxObservacionDto(b.Id, b.Codigo ?? b.Nombre, u.Nombre, b.Estado));
        return lista.OrderBy(b => b.UnidadNombre, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Codigo, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- observacion sin episodio hijo (Q1 c, G10) ----------

    public async Task<UrgenciasEpisodioDto> PasarAObservacionAsync(Guid episodioId, Guid boxLocationId, string? nota, bool tienePermisoUbicar,
        CancellationToken ct = default)
    {
        if (!tienePermisoUbicar) throw new InvalidOperationException("Pasar a observacion requiere el permiso urgencias.ubicar.");
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (e.Estado != EpisodioEstado.InProgress)
                throw new InvalidOperationException("Solo un paciente en atencion medica pasa a observacion.");
            var box = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == boxLocationId, ct)
                ?? throw new InvalidOperationException("El box no existe.");
            var unidad = await EpisodiosDb.UnidadDeAsync(db, box, ct);
            if (unidad is null || unidad.Servicio != LocationServicio.Observacion || !unidad.Activo)
                throw new InvalidOperationException("El recurso no pertenece a una unidad de observacion activa.");
            if (await SedeDeAsync(db, unidad, ct) != e.SucursalId) throw new InvalidOperationException("La unidad de observacion es de otra sede.");
            if (box.Estado != LocationEstado.Disponible) throw new InvalidOperationException("El box de observacion no esta disponible.");
            var antes = new { e.UnidadActualId, e.UbicacionActualId };
            var conBox = await db.EpisodioUbicaciones.AnyAsync(u => u.EpisodioId == e.Id && u.Hasta == null && !u.EsReserva, ct);
            // 8.1: el box de origen pasa a Limpieza y UnidadActualId se recalcula desde el box de observacion.
            if (conBox)
                await ubicaciones.MoverAsync(db, new MoverUbicacionCmd(e.Id, boxLocationId, UbicacionMotivo.Traslado, Txt(nota), false), false, ct);
            else
                await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(e.Id, boxLocationId, UbicacionMotivo.Traslado, Txt(nota)), ct);
            audit.Auditar(db, tenant, "urgencias.observacion_pasar", nameof(Episodio), e.Id, antes, new { e.UnidadActualId, e.UbicacionActualId }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }
}
