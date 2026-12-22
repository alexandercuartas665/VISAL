using Visal.Application.Common;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Visal.Application.Facturacion.Selectors;
using Visal.Application.Tenancy;
using Visal.Domain.Common;
using Visal.Domain.Enums;

namespace Visal.Application.Facturacion.Builders;

/// <summary>
/// Builder del snapshot Relacion de Facturas (Tipo 1 del motor). Produce las 41
/// columnas EXACTAS del template EPS/MinSalud — nombres, orden, tildes rotas
/// incluidas (spec: "07. Facturacion / 2. Snapshot Relacion de Facturas").
///
/// Este builder es intencionalmente delgado: NO conoce reglas de negocio sobre
/// que se factura. Solo (a) parsea los filtros del JSON, (b) pide los "hechos
/// facturables" al <see cref="IRelacionFacturasSelector"/> y (c) mapea cada
/// hecho a un diccionario columna->valor. Iteraciones sobre "que cuenta como
/// facturado" viven en el selector, no aqui.
/// </summary>
public sealed class SnapshotRelacionFacturasBuilder(
    IRelacionFacturasSelector selector,
    IConfiguracionClinicaService? config = null) : ISnapshotBuilder
{
    public TipoSnapshot TipoAplicable => TipoSnapshot.RelacionFacturas;

    // Orden EXACTO del template EPS "RELACION FACTURAS VISAL RT final v0.xlsx".
    // NO reformatear los espacios ni las tildes — cualquier cambio rompe la
    // validacion de la EPS al radicar.
    public IReadOnlyList<string> Columnas => ColumnasPlantilla;

    /// <summary>Las columnas del snapshot como lista estatica (IMP-101: las reusa el Constructor de Reportes).</summary>
    public static IReadOnlyList<string> ColumnasPlantilla { get; } = new[]
    {
        "Consecutivo Factura",                        //  1
        "Orden",                                      //  2
        "Contrato",                                   //  3
        "codigo habilitacion ",                       //  4  (con espacio final del template)
        "Sede",                                       //  5  (agregada por spec EPS julio 2026)
        "Regimen",                                    //  6
        "Archivo json",                               //  7
        "Autorizacion",                               //  8
        "Tipo_Id",                                    //  9
        "Identificación",                             // 10
        "Primer Apellido",                            // 11
        "Segundo Apellido",                           // 12
        "Primer Nombre",                              // 13
        "Segundo Nombre",                             // 14
        "Fecha de Nacimiento",                        // 15
        "Sexo",                                       // 16
        "Fecha suministro de tecnologia",             // 17
        "Hora",                                       // 18
        "CUPS",                                       // 19
        "Codigo Externo (Factura)",                   // 20
        "Cantidad",                                   // 21
        "Descripción del procedimiento (Factura)",    // 22
        "Valor Unitario",                             // 23
        "Vr Cuota Moderadora ",                       // 24  (con espacio final)
        "Copago o Pago Compartido",                   // 25
        "Valor Total",                                // 26
        "Diagnóstico",                                // 27
        "TipoDocProfesional",                         // 28
        "DocumentoProf",                              // 29
        "NomProf",                                    // 30
        "Finalidad",                                  // 31
        "Causa Externa",                              // 32
        "Modalidad Atención",                         // 33
        "Vía de Ingreso",                             // 34
        "Grupo Servicios",                            // 35
        "Servicios",                                  // 36
        "Nacionalidad",                               // 37
        "Departamento",                               // 38
        "Municipio",                                  // 39
        "Dirección",                                  // 40
        "Telefono",                                   // 41
        "Correo electrónico",                         // 42
        // Columnas internas de trazabilidad (fuera del template EPS de 42), al FINAL
        // para no alterar el orden validado por la EPS. Muestran los codigos cortos
        // (primeros 8 hex) para conciliar contra el modulo Ordenes.
        "HC N°",                                      // 43  Id de la Historia Clinica (8 hex)
        "Cód. Asignación",                            // 44  Consecutivo por SERVICIO (AS-NNNNNN); en cabecera de paquete, la autorizacion
        "Cód. Paquete",                               // 45  Codigo del paquete con el que se presto el servicio
        "Autorizacion con archivo",                   // 46  SI/NO: el numero de autorizacion tiene PDF guardado
        "Historia con listado firmas",                // 47  Cantidad de archivos "Lista de firmas" colgados de la HC
        "Autorizacion cargada por",                   // 48  Usuario que cargo la autorizacion (vacio en historicas)
        "Origen autorizacion",                        // 49  Modulo por el que entro la autorizacion (vacio en historicas)
        "Listado firmas cargado por",                 // 50  Usuario(s) que cargaron los "Lista de firmas" de la HC
        "Validacion IA",                              // 51  Ultimo veredicto del agente revisor IA (Aprobado/Rechazado)
        "Confianza IA (%)",                           // 52  Confianza de ese veredicto (0-100)
        "Hallazgos IA",                               // 53  Cantidad de hallazgos de ese veredicto
        "Observacion IA"                              // 54  Nota/concepto del agente
    };

    /// <summary>
    /// Descripciones de cada columna copiadas EXACTAS de la fila 2 del template
    /// EPS (columnas sin descripcion en el Excel quedan sin entrada aqui — la
    /// UI usa null como default). Sirven de valor inicial al configurar
    /// columnas del snapshot; el tenant puede sobrescribirlas.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Descripciones { get; } = new Dictionary<string, string?>
    {
        ["Consecutivo Factura"]                     = "Numero de factura",
        ["Contrato"]                                = "sale del modulo de admision casilla contrato",
        ["codigo habilitacion "]                    = "Config Interoperabilidad -> Credenciales por sede (ambiente activo). Fallback: campo directo de la sucursal.",
        ["Sede"]                                    = "Nombre de la sede que atendio (Sucursal del paciente)",
        ["Regimen"]                                 = "sale del modulo de admision casilla tipo usuario",
        ["Autorizacion"]                            = "Asignacion.CodigoAutorizacion — se captura al asignar el servicio al paciente en /asignacion",
        ["Tipo_Id"]                                 = "sale del modulo de admision Datos del paciente",
        ["Archivo json"]                            = "Tipo de archivo RIPS del modulo del servicio prestado (Catalogo /config/tipos-servicio → TipoArchivoRips: AC/AP/AT/AM)",
        ["Fecha suministro de tecnologia"]          = "sale del modulo de coordinacion momento que asigna el servicio",
        ["CUPS"]                                    = "sale del modulo de asignacion, cuando se selecciona el servicio y la cantidad al momento de asignar",
        ["Codigo Externo (Factura)"]                = "Mismo valor que CUPS — la EPS lo espera duplicado para trazabilidad interna de la factura",
        ["Cantidad"]                                = "1 por fila — cada HC Cerrada representa un servicio individual facturable",
        ["Descripción del procedimiento (Factura)"] = "Nombre del servicio asignado al paciente (Asignacion.NombreServicio). Si no hay asignacion, fallback: descripcion del CUPS",
        ["Valor Unitario"]                          = "Tarifa del servicio pactada en el contrato (Aseguradoras → Contratos → Servicios → columna Tarifa)",
        ["Vr Cuota Moderadora "]                    = "Cuota moderadora que pago el paciente. Sale de /asignacion cuando el operador marca TipoPago=CUOTA (valor real o sugerido por el catalogo cuotas-copagos)",
        ["Copago o Pago Compartido"]                = "Copago que pago el paciente. Sale de /asignacion cuando el operador marca TipoPago=COPAGO (valor real o sugerido por el catalogo cuotas-copagos)",
        ["Valor Total"]                             = "Cantidad × Valor Unitario. Con cantidad=1 por fila, coincide con la tarifa del servicio",
        ["Diagnóstico"]                             = "Modulo de atencion, historia clinica",
        ["TipoDocProfesional"]                      = "Modulo de atencion datos del profesional que realiza la historia clinica",
        ["Finalidad"]                               = "Modulo atencion, cuando el profesional llena la historia clinica",
        ["Modalidad Atención"]                      = "Aseguradoras → Contratos → Servicios → columna MODALIDAD FACT. (config del servicio del contrato, editable en masa desde \"Actualizar en masa\")",
        ["Vía de Ingreso"]                          = "Modulo de admision",
        ["Grupo Servicios"]                         = "Aseguradoras → Contratos → Servicios → columna GRUPO SERV. FACT. (config del servicio del contrato, editable en masa desde \"Actualizar en masa\")",
        ["Servicios"]                               = "Aseguradoras → Contratos → Servicios → columna SERVICIO FACT. (config del servicio del contrato, editable en masa desde \"Actualizar en masa\")",
        ["Nacionalidad"]                            = "sale del modulo de admision Datos del paciente",
        ["Dirección"]                               = "Direccion de la sede que atendio; o del paciente si al generar se marco 'Usar datos del paciente'",
        ["Telefono"]                                = "Telefono de la sede que atendio; o del paciente si al generar se marco 'Usar datos del paciente'",
        ["Correo electrónico"]                      = "Correo de la sede que atendio; o del paciente si al generar se marco 'Usar datos del paciente'",
        ["HC N°"]                                   = "Consecutivo publico de la Historia Clinica (HC-000123). Para conciliar contra el modulo Ordenes. No forma parte del template EPS.",
        ["Cód. Asignación"]                         = "Consecutivo publico de la asignacion POR SERVICIO (AS-000045) en las lineas de detalle. En la CABECERA de un paquete muestra 'Aut. <numero>' porque el paquete se agrupa y cobra una vez por autorizacion. No forma parte del template EPS.",
        ["Cód. Paquete"]                            = "Codigo del paquete con el que se presto el servicio (Asignacion.PaqueteCodigo), sin el sufijo de modalidad d/f. Se captura en /asignacion al aplicar un paquete; vacio si el servicio no nacio de un paquete. Cada paquete agrega ademas una LINEA PRIMARIA (cabecera) con CUPS=codigo de paquete, descripcion=nombre del paquete y valor=valor pactado; sus HC de detalle van con valor 0. No forma parte del template EPS.",
        ["Autorizacion con archivo"]                = "SI/NO: indica si el numero de autorizacion de la fila tiene un PDF de autorizacion guardado en la asignacion (Asignacion.PdfAutorizacionUrl). Es la MISMA condicion que usa el archivo AUTOTIZACIONES de Cuenta Medica: SI => ese numero aportara un PDF al ZIP; NO => no hay archivo cargado para esa autorizacion. Vacio cuando la fila no trae numero de autorizacion. No forma parte del template EPS.",
        ["Historia con listado firmas"]             = "Cantidad de archivos con tipologia 'Lista de firmas' colgados de ESTA Historia Clinica (nota_medica_documentos.categoria = 'Lista de firmas', por historia_clinica_id). Conteo por HC: 0 si la historia no tiene ninguno. En la CABECERA de un paquete queda vacio (no es una HC real). No forma parte del template EPS.",
        ["Autorizacion cargada por"]                = "Nombre del usuario que cargo/completo la autorizacion de la fila (Asignacion.AutorizacionCargadaPorNombre, denormalizado al cargarla desde cualquier modulo). Vacio en autorizaciones historicas (anteriores a esta funcionalidad, sin registro de usuario) y cuando la fila no trae autorizacion. No forma parte del template EPS.",
        ["Origen autorizacion"]                     = "Modulo por el que entro la autorizacion (Asignacion.AutorizacionOrigenModulo): 'Asignaciones', 'Ordenes Clinicas', 'Asignacion por agendas'. Vacio en autorizaciones historicas y cuando la fila no trae autorizacion. No forma parte del template EPS.",
        ["Listado firmas cargado por"]              = "Nombre(s) del/los usuario(s) que cargaron los documentos con tipologia 'Lista de firmas' de ESTA Historia Clinica (NotaMedicaDocumento.CreatedBy, por historia_clinica_id). Si hay varios usuarios distintos, se listan separados por coma (ordenados por fecha de carga). Vacio si la HC no tiene ningun 'Lista de firmas'. En la CABECERA de un paquete queda vacio (no es una HC real). No forma parte del template EPS.",
        ["Validacion IA"]                           = "Resultado de la ULTIMA validacion del agente revisor clinico IA sobre ESTA Historia Clinica: 'Aprobado' o 'Rechazado'. Toma la corrida mas reciente (auditoria al cerrar la historia, intento de cierre o revision desde Ordenes Clinicas). Vacio si la HC nunca fue validada por el agente y en la CABECERA de un paquete. Es el concepto del agente, no la decision del revisor humano. No forma parte del template EPS.",
        ["Confianza IA (%)"]                        = "Confianza (0 a 100) que el agente revisor IA asigno a su ultima validacion de ESTA Historia Clinica. Vacio si no hay validacion IA. No forma parte del template EPS.",
        ["Hallazgos IA"]                            = "Cantidad de hallazgos que reporto el agente revisor IA en su ultima validacion de ESTA Historia Clinica (0 si no reporto ninguno). El detalle se consulta en Ordenes Clinicas > Log del agente. Vacio si no hay validacion IA. No forma parte del template EPS.",
        ["Observacion IA"]                          = "Nota/concepto del agente revisor IA en su ultima validacion de ESTA Historia Clinica. Vacio si no hay validacion IA. No forma parte del template EPS.",
    };

    public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ConstruirAsync(
        string filtrosJson,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Un snapshot puede cubrir UNA aseguradora (campo "aseguradoraId") o VARIAS
        // unidas en un solo archivo (campo "aseguradoraIds", cuando el usuario marco
        // "Unir todo en un solo snapshot"). ParsearFiltrosLista devuelve un filtro por
        // aseguradora; corremos el selector por cada una y concatenamos las filas. Cada
        // EPS resuelve el contrato del paciente contra SUS propios contratos, asi que no
        // hay HC duplicadas entre EPS (una HC pertenece al contrato de una sola EPS).
        var filtrosLista = ParsearFiltrosLista(filtrosJson);
        // Correo de respaldo del paciente (config por tenant). Se usa solo cuando el
        // snapshot se genera con "usar datos del paciente" y el paciente no trae correo.
        var correoDefaultPaciente = config is null ? null : await config.GetCorreoDefaultPacienteAsync(ct);
        foreach (var filtros in filtrosLista)
        {
            var hechos = await selector.SelectAsync(filtros, ct);
            foreach (var h in hechos)
            {
                ct.ThrowIfCancellationRequested();
                yield return Mapear(h, filtros.UsarDatosPaciente, correoDefaultPaciente);
            }
        }
    }

    // IMP-101: internal para que el Constructor de Reportes arme las mismas celdas que el Snapshot.
    internal static Dictionary<string, object?> Mapear(RelacionFacturasHecho h, bool usarDatosPaciente, string? correoDefaultPaciente)
    {
        // v3: la HC es la unidad base. Los campos de asignacion/turno/sesion/
        // servicio ya no aplican (prod no genera esos registros). Los dejamos
        // en null explicito para que la EPS reciba filas consistentes aunque
        // incompletas — el flujo de facturacion posterior debera completarlos.
        // Fecha/hora de la fila = la de ATENCION (lo que muestra Ordenes Clinicas y lo
        // que se imprime), NO la de cierre de la HC. Pueden diferir varios dias: una HC
        // atendida el 26-sep puede cerrarse el 29-sep, y la EPS necesita la fecha real de
        // atencion. Fallback a cierre/updated/created cuando la HC no tiene fecha_atencion.
        var fechaBase = h.Hc.FechaAtencion ?? h.Hc.FechaCierre ?? h.Hc.UpdatedAt ?? h.Hc.CreatedAt;
        var fechaLocal = fechaBase.ToLocalTime();

        return new Dictionary<string, object?>
        {
            ["Consecutivo Factura"] = null,                                    //  1  — proceso posterior
            ["Orden"] = null,                                                  //  2  — vacio por ahora
            ["Contrato"] = h.Contrato?.CodigoContrato,                         //  3  - codigo del contrato de la EPS
            ["codigo habilitacion "] = h.CodigoHabilitacionResuelto,           //  4  — credencial interop x sede (fallback Sucursal.CodigoHabilitacion)
            ["Sede"] = h.Sucursal?.Nombre,                                     //  5  — nombre de la sede que atendio
            // 6 — "Tipo Usuario" de Admision (catalogo, primer tab), NO el campo Regimen (texto libre).
            ["Regimen"] = h.TipoUsuarioNombre,                                 //  6
            ["Archivo json"] = h.TipoArchivoRips,                              //  7  — TipoArchivoRips del catalogo tipo servicio (AC/AP/AT/AM)
            ["Autorizacion"] = NormalizarAutorizacion(h.CodigoAutorizacion),   //  8  — Asignacion.CodigoAutorizacion (null si es "." o vacio)
            ["Tipo_Id"] = h.Paciente.TipoDocumento,                            //  9
            ["Identificación"] = h.Paciente.NumeroDocumento,                   // 10
            ["Primer Apellido"] = h.Paciente.PrimerApellido,                   // 11
            ["Segundo Apellido"] = h.Paciente.SegundoApellido,                 // 12
            ["Primer Nombre"] = h.Paciente.PrimerNombre,                       // 13
            ["Segundo Nombre"] = h.Paciente.SegundoNombre,                     // 14
            ["Fecha de Nacimiento"] = h.Paciente.FechaNacimiento?.ToString("yyyy-MM-dd"), // 15
            ["Sexo"] = NormalizarSexo(h.Paciente.Sexo),                        // 16 — RIPS pide 1 letra (F/M)
            ["Fecha suministro de tecnologia"] = fechaLocal.ToString("yyyy-MM-dd"), // 17 — fecha de ATENCION de la HC (no la de cierre)
            ["Hora"] = fechaLocal.ToString("HH:mm"),                           // 18 — hora de atencion; RIPS pide HH:mm (sin segundos)
            ["CUPS"] = h.CupsCodigo,                                           // 19
            ["Codigo Externo (Factura)"] = h.CupsCodigo,                       // 20 — misma clave que CUPS (spec EPS)
            ["Cantidad"] = 1,                                                  // 21 — 1 HC = 1 fila
            ["Descripción del procedimiento (Factura)"] = h.NombreServicio ?? h.CupsDescripcion, // 22 — nombre del servicio asignado
            ["Valor Unitario"] = h.ValorUnitario,                              // 23 — ServicioContrato.Tarifa
            ["Vr Cuota Moderadora "] = h.ValorCuotaModeradora ?? 0m,           // 24 — Asignacion (TipoPago=CUOTA); default 0 si no aplica
            ["Copago o Pago Compartido"] = h.ValorCopago ?? 0m,                // 25 — Asignacion (TipoPago=COPAGO); default 0 si no aplica
            ["Valor Total"] = h.ValorTotal ?? h.ValorUnitario,                 // 26 — ServicioContrato.ValorTotal (Tarifa x cant tope) o fallback a Tarifa unitaria
            ["Diagnóstico"] = h.Paciente.Cie10Codigo ?? h.Paciente.DiagnosticoPrincipal, // 27
            ["TipoDocProfesional"] = h.Profesional?.TipoDocumento,             // 28
            ["DocumentoProf"] = h.Profesional?.NumeroDocumento,                // 29
            ["NomProf"] = h.Profesional?.NombreCompleto,                       // 30
            ["Finalidad"] = h.Hc.RipsFinalidadCodigo,                          // 31
            ["Causa Externa"] = h.Hc.RipsCausaExternaCodigo,                   // 32
            ["Modalidad Atención"] = h.ModalidadFacturacion,                   // 33 — ServicioContrato.ModalidadFacturacion
            ["Vía de Ingreso"] = h.Hc.RipsViaIngresoCodigo,                    // 34
            ["Grupo Servicios"] = h.GrupoServicioFacturacion,                  // 35 — ServicioContrato.GrupoServicioFacturacion
            ["Servicios"] = h.ServicioFacturacion,                             // 36 — ServicioContrato.ServicioFacturacion
            ["Nacionalidad"] = h.NacionalidadNombre ?? "COLOMBIA",             // 37
            ["Departamento"] = h.DepartamentoNombre,                           // 38
            ["Municipio"] = h.MunicipioNombre,                                 // 39
            // 40-42 — direccion/telefono/correo: del PACIENTE si usarDatosPaciente, si no de la sede.
            // El correo cae al correo por defecto del tenant (config de pacientes) cuando el
            // paciente no tiene correo propio; si tampoco hay default queda en blanco.
            ["Dirección"] = usarDatosPaciente ? h.Paciente.Direccion : h.Sucursal?.Direccion,
            // UN solo telefono: el campo del paciente/sede suele traer varios ("310... - 315...",
            // "310... y 315...") y la EPS espera uno. Se toma el primero (ver TelefonoPrincipal).
            ["Telefono"] = TelefonoPrincipal.Primero(usarDatosPaciente ? h.Paciente.Telefono : h.Sucursal?.Telefono),
            ["Correo electrónico"] = usarDatosPaciente
                ? (string.IsNullOrWhiteSpace(h.Paciente.Email) ? correoDefaultPaciente : h.Paciente.Email)
                : h.Sucursal?.Email,
            // Trazabilidad interna (fuera del template EPS): consecutivo publico
            // legible (HC-000123 / AS-000045). El AS sale POR SERVICIO (asignacion.Consecutivo);
            // null solo si la HC no nacio de una asignacion.
            ["HC N°"] = CodigoPublico.Hc(h.Hc.Consecutivo),                    // 43 — consecutivo de la HC
            // 44 — Cód. Asignación. Detalle y servicios sueltos: consecutivo por SERVICIO (AS-NNNNNN).
            // CABECERA de paquete (agrupada por autorizacion): "Aut. <num>" porque agrupa varios
            // lotes bajo esa autorizacion; si la cabecera no trae autorizacion, cae al consecutivo.
            ["Cód. Asignación"] = h.EsLineaPaquetePrimaria
                ? (NormalizarAutorizacion(h.CodigoAutorizacion) is string _aut
                    ? $"Aut. {_aut}"
                    : (h.AsignacionConsecutivo is long _acp ? CodigoPublico.Asignacion(_acp) : null))
                : (h.AsignacionConsecutivo is long _ac ? CodigoPublico.Asignacion(_ac) : null),
            ["Cód. Paquete"] = h.PaqueteCodigo,                               // 45 — codigo del paquete con el que se presto el servicio
            // 46 — SI/NO si el numero de autorizacion tiene PDF guardado. Vacio si la fila
            // no trae numero de autorizacion (nada que respaldar). Predice si ese numero
            // aportara un archivo al ZIP de AUTOTIZACIONES de Cuenta Medica.
            ["Autorizacion con archivo"] = NormalizarAutorizacion(h.CodigoAutorizacion) is null
                ? null
                : (h.AutorizacionTieneArchivo ? "SI" : "NO"),
            // 47 — cantidad de archivos "Lista de firmas" colgados de ESTA HC (conteo por
            // historia). 0 si no tiene ninguno. Vacio en la cabecera de paquete (no es una HC real).
            ["Historia con listado firmas"] = h.EsLineaPaquetePrimaria
                ? (object?)null
                : h.HistoriaListadoFirmasCount,
            // 48 — usuario que cargo la autorizacion (denormalizado al cargarla). Vacio en
            // autorizaciones historicas (sin registro) y en filas sin autorizacion.
            ["Autorizacion cargada por"] = h.AutorizacionCargadaPorNombre,
            // 49 — modulo por el que entro la autorizacion. Vacio en historicas / sin autorizacion.
            ["Origen autorizacion"] = h.AutorizacionOrigenModulo,
            // 50 — usuario(s) distintos que cargaron los "Lista de firmas" de ESTA HC. Vacio si
            // la HC no tiene ninguno y en la cabecera de paquete (no es una HC real).
            ["Listado firmas cargado por"] = h.EsLineaPaquetePrimaria
                ? (object?)null
                : h.ListadoFirmasCargadoPor,
            // 51-54 — ultima validacion del agente revisor IA de ESTA HC. Vacio si nunca se valido
            // y en la cabecera de paquete (no es una HC real).
            ["Validacion IA"] = h.EsLineaPaquetePrimaria ? null : h.ValidacionIaResultado,
            ["Confianza IA (%)"] = h.EsLineaPaquetePrimaria || h.ValidacionIaConfianza is not decimal confIa
                ? (object?)null
                : (int)Math.Round(confIa * 100m, MidpointRounding.AwayFromZero),
            ["Hallazgos IA"] = h.EsLineaPaquetePrimaria || h.ValidacionIaResultado is null
                ? (object?)null
                : h.ValidacionIaHallazgos ?? 0,
            ["Observacion IA"] = h.EsLineaPaquetePrimaria ? null : h.ValidacionIaNota,
        };
    }

    // Autorizacion viene de Asignacion.CodigoAutorizacion. Legacy tiene "." como
    // placeholder de "sin autorizacion" — la EPS lo quiere en blanco/null. Lo
    // colapsamos aqui para no ensuciar cada snapshot generado.
    private static string? NormalizarAutorizacion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return null; }
        var trimmed = raw.Trim();
        if (trimmed == "." || trimmed == "-" || trimmed == "0") { return null; }
        return trimmed;
    }

    // RIPS acepta un solo caracter para sexo: F o M. En BD se guarda como
    // "FEMENINO"/"MASCULINO" (o mixto historico) — normalizamos a la letra
    // inicial mayuscula. Cualquier cosa que no empiece con F/M sale null.
    private static string? NormalizarSexo(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return null; }
        var c = char.ToUpperInvariant(raw.Trim()[0]);
        return c == 'F' || c == 'M' ? c.ToString() : null;
    }

    private static List<RelacionFacturasFiltros> ParsearFiltrosLista(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = doc.RootElement;

        // Aseguradora(s): "aseguradoraIds" (array, snapshot unificado) tiene prioridad;
        // si no viene, se usa "aseguradoraId" (singular, snapshot por EPS). Los demas
        // filtros (sedes, contratos, fechas, pacientes, usarDatosPaciente) son comunes a
        // todas las EPS del snapshot.
        var asegIds = new List<Guid>();
        if (root.TryGetProperty("aseguradoraIds", out var aesArr) && aesArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in aesArr.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g) && !asegIds.Contains(g))
                {
                    asegIds.Add(g);
                }
            }
        }
        if (asegIds.Count == 0 && root.TryGetProperty("aseguradoraId", out var ae)
            && ae.ValueKind == JsonValueKind.String && Guid.TryParse(ae.GetString(), out var aseg))
        {
            asegIds.Add(aseg);
        }
        // Sin aseguradora parseable: un filtro con Guid.Empty (el selector no traera
        // nada), para mantener el comportamiento historico de 1 filtro.
        if (asegIds.Count == 0) { asegIds.Add(default); }

        List<Guid>? sedes = null;
        if (root.TryGetProperty("sucursalIds", out var se) && se.ValueKind == JsonValueKind.Array)
        {
            sedes = new List<Guid>();
            foreach (var e in se.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g))
                {
                    sedes.Add(g);
                }
            }
        }

        // Filtro opcional por contrato (lista blanca de ContratoAseguradora.Id). Mismo
        // patron que sucursalIds. Vacio/ausente => no acota (todos los contratos de la EPS).
        List<Guid>? contratos = null;
        if (root.TryGetProperty("contratoIds", out var ce) && ce.ValueKind == JsonValueKind.Array)
        {
            contratos = new List<Guid>();
            foreach (var e in ce.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g))
                {
                    contratos.Add(g);
                }
            }
        }

        var hoy = DateTime.Today;
        var fechaIni = new DateOnly(hoy.Year, hoy.Month, 1);
        var fechaFin = DateOnly.FromDateTime(hoy);
        if (root.TryGetProperty("fechaInicio", out var fi) && fi.ValueKind == JsonValueKind.String
            && DateOnly.TryParse(fi.GetString(), out var fiParsed))
        {
            fechaIni = fiParsed;
        }
        if (root.TryGetProperty("fechaFin", out var ff) && ff.ValueKind == JsonValueKind.String
            && DateOnly.TryParse(ff.GetString(), out var ffParsed))
        {
            fechaFin = ffParsed;
        }

        // Filtro de pacientes (para pruebas): acepta varios. Formato nuevo
        // "pacienteQueries" (array de strings); se mantiene compat con el formato
        // viejo "pacienteQuery" (string unico) de snapshots previos.
        var pacienteQueries = new List<string>();
        if (root.TryGetProperty("pacienteQueries", out var pqs) && pqs.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in pqs.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    var s = el.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) { pacienteQueries.Add(s.Trim()); }
                }
            }
        }
        if (root.TryGetProperty("pacienteQuery", out var pq) && pq.ValueKind == JsonValueKind.String)
        {
            var s = pq.GetString();
            if (!string.IsNullOrWhiteSpace(s)) { pacienteQueries.Add(s.Trim()); }
        }
        var pacienteQueriesFinal = pacienteQueries.Count > 0
            ? pacienteQueries.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : null;

        // Flag: usar datos de contacto del PACIENTE (direccion/telefono/correo) en vez
        // de los de la sede. Default false (datos de la sede, comportamiento historico).
        var usarDatosPaciente = root.TryGetProperty("usarDatosPaciente", out var udp)
            && (udp.ValueKind == JsonValueKind.True
                || (udp.ValueKind == JsonValueKind.String && bool.TryParse(udp.GetString(), out var b) && b));

        // IMP-146: HC puntuales para agregar filas a un snapshot existente (servidor MCP). Ausente => sin cambio.
        List<Guid>? hcIds = null;
        if (root.TryGetProperty("historiaClinicaIds", out var hce) && hce.ValueKind == JsonValueKind.Array)
        {
            hcIds = new List<Guid>();
            foreach (var e in hce.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var g)) { hcIds.Add(g); }
            }
        }

        // Un filtro por aseguradora, compartiendo el resto de parametros. El selector
        // intersecta la lista blanca de contratos con los de CADA EPS, asi que pasar la
        // union de contratos marcados es correcto (cada EPS solo ve los suyos).
        return asegIds
            .Select(a => new RelacionFacturasFiltros(a, sedes, fechaIni, fechaFin, pacienteQueriesFinal, usarDatosPaciente, contratos,
                HistoriaClinicaIds: hcIds))
            .ToList();
    }
}
