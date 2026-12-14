namespace Visal.Application.Tenancy.Reportes;

/// <summary>
/// Plano del reporte CENSO (Ola 4) definido en codigo: materializa el Excel multi-hoja
/// canonico (Censo 2026) como una plantilla lista para el tenant. Reusa el modelo semantico
/// y el motor; solo referencia campos/entidades que YA existen en el catalogo. El tenant lo
/// crea de un clic ("Plantilla CENSO 2026") y luego lo edita/clona como cualquier reporte.
///
/// Cubre los arquetipos del censo:
///  1. Base de Pacientes (detalle)
///  2. Ingreso de Pacientes (detalle con cruce a paciente; bitacora con SLA en minutos)
///  3. Satisfaccion de Usuarios SIAU (detalle con cruce a paciente)
///  4. Indice de Morbilidad (agregado: conteo + % del total, ordenado)
///  5. Consolidado Encuesta (agregado + pivote por mes)
///
/// La hoja "Ingreso de Pacientes" sale del historico de referencias + su ingreso (IMP-81 + enlace
/// ingreso->referencia 2026-12-14): una fila por evento, no por paciente.
/// </summary>
public static class CensoBlueprint
{
    public const string Nombre = "Censo 2026";

    public static GuardarPlantillaRequest Crear()
    {
        var hojas = new List<ReporteHojaDef>
        {
            // "Ingreso de Pacientes" va primera para coincidir con la primera pestana del Excel.
            IngresoPacientes(),
            BasePacientes(),
            Satisfaccion(),
            IndiceMorbilidad(),
            IndiceMortalidad(),
            ConsolidadoEncuesta(),
        };

        // Parametros de ejecucion (globales): se piden al descargar y se aplican a TODAS las
        // hojas via los filtros enlazados por ParamClave. Si se dejan vacios, esa hoja no se
        // filtra por ese parametro (censo completo).
        var parametros = new List<ReporteParametroDef>
        {
            new("sede", "Sede", ReporteParametroTipo.Lista, ReporteParametroFuente.Sedes),
            new("rango_fecha", "Rango de fechas (inicial / final)", ReporteParametroTipo.RangoFecha),
            // Filtro de paciente (documento exacto): pensado para PRUEBAS, generar el censo de un
            // solo paciente. Enlazado como Eq en las 6 hojas (numero_documento en las de paciente,
            // paciente.numero_documento en las de encuesta). Vacio = censo completo (no filtra).
            new("paciente", "Paciente (documento, para pruebas)", ReporteParametroTipo.Texto),
            // El Barthel NO es un parametro opcional: es una condicion fija de la hoja "Base de
            // Pacientes" (ver sus Existencias). No se pide al descargar.
        };

        return new GuardarPlantillaRequest(
            Nombre,
            Descripcion: "Censo institucional multi-hoja: base de pacientes, satisfaccion SIAU, indice de morbilidad y consolidado de encuesta.",
            Categoria: "Censo",
            Orden: 0,
            Activo: true,
            Hojas: hojas,
            MostrarEncabezado: true,
            Codigo: "PP-FO-CENSO",
            Version: "1",
            Subtitulo: "Censo 2026",
            Parametros: parametros);
    }

    // Claves de los parametros de ejecucion (una sola fuente de verdad para los filtros).
    private const string ParamSede = "sede";
    private const string ParamRangoFecha = "rango_fecha";
    private const string ParamPaciente = "paciente";

    // Codigo del FormDefinition de la escala Barthel (destino de la relacion de formularios).
    private const string CodigoBarthel = "PP-FO-46";

    // Hoja "Base de Pacientes": mapea 1:1 las 36 columnas del Excel canonico (A..AJ). El Excel la
    // divide en 3 pestanas por region (Valle/Cauca/Popayan); aqui es UNA sola hoja filtrable por la
    // Sede (y su Departamento operativo) via el parametro de ejecucion. Columnas derivadas/denormalizadas:
    //  - C Mes Ingreso = ano-mes de Fecha Ingreso (derivado, hora local, sin columna nueva).
    //  - Q Puntaje Barthel = BarthelTotal (denormalizado desde la escala PP-FO-46 al cerrarla).
    //  - V Medicamento Controlado = nombre del catalogo "Med Contratado" (SI/NO) de la admision.
    //  - AC Nombre Familiar Responsable = ContactoEmergencia (contacto principal del paciente).
    // La hoja lista SOLO pacientes atendidos (con Fecha de Atencion); el rango de fechas, si se
    // pide al descargar, acota por esa misma Fecha de Atencion.
    private static ReporteHojaDef BasePacientes() =>
        ReporteHojaDef.Detalle("Base de Pacientes", "paciente",
            columnas:
            [
                new("numero_documento", "ID"),                   // A
                new("fecha_ingreso", "Fecha Ingreso"),           // B
                new("mes_ingreso", "Mes Ingreso"),               // C (derivado)
                new("fecha_egreso", "Fecha De Egreso"),          // D
                new("estado", "Estado Paciente"),                // E
                new("contrato_principal", "Contrato"),           // F
                new("ips_comenta.nombre", "IPS que comenta"),    // F2 (cruce a aseguradora)
                new("clasif_paciente.nombre", "Clasificacion"),  // G
                new("condicion", "Condicion"),                   // H
                new("tipo_documento", "Tipo ID"),                // I
                new("primer_apellido", "Primer Apellido"),       // J
                new("segundo_apellido", "Segundo Apellido"),     // K
                new("primer_nombre", "Primer Nombre"),           // L
                new("segundo_nombre", "Segundo Nombre"),         // M
                new("edad", "Edad"),                             // N
                new("fecha_nacimiento", "Fecha de Nacimiento"),  // O
                new("sexo", "Sexo"),                             // P
                new("puntaje_barthel", "Puntaje Barthel"),       // Q (denormalizado)
                new("cie10", "CIE10"),                           // R
                new("diagnostico_principal", "Diagnostico principal"), // S
                new("cie10_2", "CIE10 - 2"),                     // T
                new("diagnostico_secundario", "Diagnostico Secundario"), // U
                new("med_contratado.nombre", "Medicamento Controlado"), // V (catalogo Med Contratado SI/NO)
                new("tutela", "Tutela"),                         // W
                new("direccion", "Direccion"),                   // X
                new("barrio", "Barrio"),                         // Y
                new("telefono", "Telefono Paciente"),            // Z
                new("departamento.nombre", "Departamento"),      // AA (residencia)
                new("ciudad", "Ciudad"),                         // AB
                new("contacto_emergencia", "Nombre Familiar Responsable"), // AC
                new("email", "Correo Electronico"),              // AD
                new("regimen", "Regimen de Afiliacion"),         // AE (ultima columna)
            ],
            filtros:
            [
                new("sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("primer_apellido"), new("primer_nombre")]) with
        {
            // Solo pacientes ATENDIDOS: deben tener al menos una Historia Clinica (EXISTS, no
            // multiplica filas). Si el usuario pide rango de fechas, la atencion se acota por la
            // fecha_atencion de la HC; sin rango = todo lo atendido.
            Existencias =
            [
                new ReporteExisteDef(
                    TargetEntityKey: "historia",
                    LocalProperty: nameof(Visal.Domain.Entities.Paciente.Id),
                    TargetProperty: nameof(Visal.Domain.Entities.HistoriaClinica.PacienteId),
                    FechaCampoRef: "fecha_atencion",
                    ParamClave: ParamRangoFecha),
                // Condicion FIJA de la hoja (no es un parametro opcional): el paciente debe tener
                // ALGUNA Historia Clinica (en la vida, sin acotar por rango) cuyo formato apunte, en
                // Relaciones de formularios, al Barthel (PP-FO-46). Siempre se aplica.
                new ReporteExisteDef(
                    TargetEntityKey: "historia",
                    LocalProperty: nameof(Visal.Domain.Entities.Paciente.Id),
                    TargetProperty: nameof(Visal.Domain.Entities.HistoriaClinica.PacienteId),
                    FormatoRelDestinoCodigo: CodigoBarthel),
            ],
        };

    // Hoja "Ingreso de Pacientes": sale del HISTORICO de referencias (una fila por evento = una
    // referencia + su ingreso), no de la ficha del paciente (que solo guarda la copia del vigente).
    // Mapea 1:1 las columnas del Excel canonico (A..AB). Rutas de cruce:
    //  - referencia: fechas, partes de hora/minuto (hora local), Mins (SLA), IPS que comenta y el
    //    Contrato DEL EVENTO (cruce "contrato" = aseguradora con la que llego esa referencia).
    //  - ingreso (cruce inverso 1:1, el ingreso guarda ReferenciaId): Ingreso SI/NO, motivo de no
    //    ingreso, responsable, condicion y motivo de ingreso.
    //  - paciente (y paciente.sede / paciente.clasif_paciente / paciente.departamento): identificacion,
    //    direccion y el Departamento operativo (Valle/Cauca) de la sede.
    // P "Motivo de no ingreso" y Q "Observaciones de Motivo de NO Ingreso" apuntan al MISMO campo
    // (decision del usuario 2026-12-14: solo se guarda el motivo de la lista).
    private static ReporteHojaDef IngresoPacientes() =>
        ReporteHojaDef.Detalle("Ingreso de Pacientes", "referencia_paciente",
            columnas:
            [
                new("mes_comentan", "Mes"),                       // A
                new("sla_minutos", "Mins"),                       // B
                new("fecha_comentan", "Fecha Comentan Paciente"), // C
                new("comentan_hora", "Comentan (24 H)"),         // D
                new("comentan_minuto", "Comentan (Minutos)"),    // E
                new("fecha_respuesta", "Fecha Respuesta"),       // F
                new("respuesta_hora", "Respuesta (24 H)"),       // G
                new("respuesta_minuto", "Respuesta (Minutos)"),  // H
                new("ips_comenta.nombre", "IPS que comenta"),    // I
                new("ingreso.usuario_ingreso", "Responsable del Ingreso"), // J
                new("paciente.sede.departamento", "Departamento"), // K (operativo: Valle/Cauca)
                new("contrato.nombre", "Contrato"),              // L (contrato del evento)
                new("paciente.clasif_paciente.nombre", "Clasificacion"), // M
                new("ingreso.condicion", "Condicion"),           // N
                new("ingreso.ingreso", "Ingreso"),               // O
                new("ingreso.motivo_ingreso.nombre", "Motivo de ingreso"), // O2 (catalogo configurable)
                new("ingreso.motivo_no_ingreso", "Motivo de no ingreso"), // P
                new("ingreso.motivo_no_ingreso", "Observaciones de Motivo de NO Ingreso"), // Q (mismo campo)
                new("paciente.tipo_documento", "Tipo ID"),       // R
                new("paciente.numero_documento", "ID"),          // S
                new("paciente.primer_apellido", "Primer Apellido"),   // T
                new("paciente.segundo_apellido", "Segundo Apellido"), // U
                new("paciente.primer_nombre", "Primer Nombre"),       // V
                new("paciente.segundo_nombre", "Segundo Nombre"),     // W
                new("paciente.direccion", "Direccion"),          // X
                new("paciente.barrio", "Barrio"),                // Y
                new("paciente.telefono", "Telefono Paciente"),   // Z
                new("paciente.departamento.nombre", "Departamento"), // AA
                new("paciente.ciudad", "Ciudad"),                // AB
            ],
            filtros:
            [
                new("paciente.sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("fecha_comentan", ReporteFiltroOp.Between, ParamClave: ParamRangoFecha),
                new("paciente.numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("fecha_comentan")]);

    // Hoja "Satisfaccion de Usuarios" (encuesta SIAU): mapea 1:1 las 18 columnas del Excel (A..R).
    // Los datos del paciente (A..H) salen del cruce a paciente; la encuesta (I..R) de la propia
    // entidad. "Mes" es el numero de la encuesta (en el Excel se ve como texto "Marzo 2026").
    private static ReporteHojaDef Satisfaccion() =>
        ReporteHojaDef.Detalle("Satisfaccion de Usuarios", "encuesta_satisfaccion",
            columnas:
            [
                new("paciente.numero_documento", "ID"),              // A
                new("paciente.tipo_documento", "Tipo ID"),           // B
                new("paciente.primer_apellido", "Primer Apellido"),  // C
                new("paciente.segundo_apellido", "Segundo Apellido"),// D
                new("paciente.primer_nombre", "Primer Nombre"),      // E
                new("paciente.segundo_nombre", "Segundo Nombre"),    // F
                new("paciente.contrato_principal", "Contrato"),      // G
                new("paciente.telefono", "Telefono Paciente"),       // H
                new("mes", "Mes"),                                   // I
                new("fecha_llamada", "FECHA DE LLAMADA SIAU"),       // J
                new("responsable_llamada", "RESPONSABLE LLAMADA SIAU"), // K
                new("pregunta1", "1. El profesional se presento oportunamente"), // L
                new("pregunta2", "2. Los profesionales se presentan de forma adecuada"), // M
                new("pregunta3", "3. Los profesionales dan indicaciones"), // N
                new("pregunta4", "4. Como calificaria su experiencia global"), // O
                new("pregunta5_texto", "5. Recomendaria a VISAL RT S.A.S a un familiar"), // P (texto de lista)
                new("persona_atiende", "PERSONA QUIEN ATIENDE LA LLAMADA"), // Q
                new("observaciones", "OBSERVACIONES LLAMADA"),       // R
            ],
            filtros:
            [
                new("paciente.sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("fecha_llamada", ReporteFiltroOp.Between, ParamClave: ParamRangoFecha),
                new("paciente.numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("mes")]);

    // Hoja "Indice Morbilidad": 1:1 con el Excel (3 columnas): CIE10, Diagnostico principal y Cant Px's,
    // ordenada descendente por conteo. El Excel la divide por region; aqui es una sola, filtrable por Sede.
    private static ReporteHojaDef IndiceMorbilidad() =>
        ReporteHojaDef.Agregado("Indice Morbilidad", "paciente",
            groupBy:
            [
                new("cie10", "CIE10"),
                new("diagnostico_principal", "Diagnostico principal"),
            ],
            agregados:
            [
                new(ReporteAgregadoFunc.Count, null, "Cant Px's"),
            ],
            filtros:
            [
                new("sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("fecha_ingreso", ReporteFiltroOp.Between, ParamClave: ParamRangoFecha),
                new("numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("Cant Px's", Desc: true)]);

    // Hoja "Consolidado Encuesta": MATRIZ fiel al Excel canonico (A..V). El pivote generico no puede
    // expresar dos bloques de pregunta con conteo + % por respuesta mas el total de llamadas efectivas
    // por mes, asi que esta hoja usa un constructor dedicado (ReporteMatrizEncuesta): la consulta base
    // trae las filas crudas (mes, pregunta4, pregunta5) ya acotadas a llamadas EFECTIVAS (Estado
    // "Realizada") y el reshaper arma, por mes, el bloque P4 (calificacion 5..1), el bloque P5
    // (recomendacion, textual) y la columna "Llamadas Efectivas". El % es conteo/total del mes.
    // Hoja "Indice de Mortalidad": cuantos pacientes fallecen por mes (pregunta del Excel hoja 5).
    // Agrupa los pacientes con Estado "FALLECIMIENTO" por el mes del deceso (fecha_fallecimiento);
    // filtrable por Sede y por rango de fecha de fallecimiento via los parametros del censo.
    private static ReporteHojaDef IndiceMortalidad() =>
        ReporteHojaDef.Agregado("Indice de Mortalidad", "paciente",
            groupBy:
            [
                new("mes_fallecimiento", "Mes"),
            ],
            agregados:
            [
                new(ReporteAgregadoFunc.Count, null, "Pacientes Fallecidos"),
            ],
            filtros:
            [
                new("estado", ReporteFiltroOp.Eq, ["FALLECIMIENTO"]),
                new("sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("fecha_fallecimiento", ReporteFiltroOp.Between, ParamClave: ParamRangoFecha),
                new("numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("mes_fallecimiento")]);

    private static ReporteHojaDef ConsolidadoEncuesta() =>
        ReporteHojaDef.Detalle("Consolidado Encuesta", "encuesta_satisfaccion",
            columnas:
            [
                new("mes", "Mes"),                       // idx 0
                new("pregunta4", "P4"),                  // idx 1
                new("pregunta5", "P5"),                  // idx 2
            ],
            filtros:
            [
                new("estado", ReporteFiltroOp.Eq, ["Realizada"]),
                new("paciente.sede_id", ReporteFiltroOp.Eq, ParamClave: ParamSede),
                new("fecha_llamada", ReporteFiltroOp.Between, ParamClave: ParamRangoFecha),
                new("paciente.numero_documento", ReporteFiltroOp.Eq, ParamClave: ParamPaciente),
            ],
            orden: [new("mes")]) with
        {
            Matriz = new ReporteMatrizEncuestaDef(
                ColMes: 0, ColP4: 1, ColP5: 2,
                TituloEsquina: "Calificacion",
                TituloMes: "Mes",
                BloqueP4: new ReporteMatrizBloqueDef(
                    "4. Como calificaria su experiencia global",
                    [new(5, "5"), new(4, "4"), new(3, "3"), new(2, "2"), new(1, "1")]),
                BloqueP5: new ReporteMatrizBloqueDef(
                    "5. Recomendaria a VISAL RT S.A.S a un familiar",
                    [
                        new(5, "Definitivamente Si"),
                        new(4, "Probablemente Si"),
                        new(3, "Ni Probable Ni Improbable"),
                        new(2, "Probablemente No"),
                        new(1, "Definitivamente NO"),
                    ]),
                TituloTotal: "Llamadas Efectivas"),
        };
}
