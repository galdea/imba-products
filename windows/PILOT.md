# Imba Context · Windows 11 x64 · Piloto privado 0.1.3-pilot.20261221.5

Para un PC Intel o AMD con Windows 11. El ZIP incluye el entorno de ejecución. Es una compilación de prueba sin firma. Si Windows bloquea el archivo, detente y anota el aviso. Mantén activadas las protecciones del equipo.

## Antes de abrir

1. Descarga el ZIP en una red privada de confianza. En PowerShell usa `Get-FileHash -Algorithm SHA256` seguido de la ruta del ZIP entre comillas. Compara todos los caracteres con el valor que muestra el Mac. Si difieren, detente.
2. Selecciona **Extraer todo** en una carpeta nueva. Usa una cuenta de Windows de pruebas sin biblioteca previa de Imba. La aplicación normal guarda reuniones en el perfil del usuario.
3. Abre **Check-Windows.cmd**. Verás una ventana de prueba que se cierra sola. Debe aparecer PASS. Comprueba almacenamiento, credenciales de prueba, recuperación de audio sintético, notas, controles y contraste. También comprueba la conversión a WAV de 16 kHz, permisos de ElevenLabs y el respaldo de Speechmatics, cuota y pérdida de respuesta con un proveedor simulado. No requiere micrófono, créditos ni inicio de sesión. Si falla, guarda el nombre del paso. Los archivos de diagnóstico quedan en una carpeta temporal. Revisa cualquier dato personal antes de compartirlos.

## Primer inicio

Abre **Imba-Context.exe**. Si tienes acceso al piloto, pulsa **Open Account** y luego **Open Google sign-in**. Usa tu propia cuenta autorizada y escribe en la app el código de ocho dígitos que aparece en tu navegador. Cierra la ventana de cuenta y pulsa **Continue**. Si cancelas o tu correo todavía no está habilitado, puedes pulsar **Continue** sin iniciar sesión y volver después desde **Account**. No necesitas claves de proveedores ni la contraseña de otra persona.

Comprueba que la bienvenida desaparezca al volver a abrir la app. **Import history** permite traer reuniones anteriores. Para la primera prueba usa una reunión nueva sin datos privados.

## Prueba manual de diez minutos

- Comprueba que no se inicia una grabación. El valor inicial incluye todo el sonido del PC. Selecciona **Microphone only** antes de iniciar una reunión de prueba sin participantes.
- Di «primera frase», pausa, di «esto se excluye», reanuda, di «última frase» y detén. Reproduce y comprueba que solo estén la primera y la última. Repite terminando en pausa. Guarda notas y vuelve a abrir la app.
- Prueba transcripción local con el idioma instalado. Si no hay reconocedor, debe indicarlo y conservar el audio. Para esta prueba local deja desactivada la transcripción automática. Comprueba búsqueda, exportación y reapertura sin red.
- Si ya iniciaste sesión, abre **Account**. Comprueba que la biblioteca de una cuenta nueva esté vacía. Si también usas la app en tu teléfono con esa cuenta, busca una palabra exclusiva de una reunión de prueba tuya. Anota el tiempo desde que termina la grabación hasta que aparece el texto tras actualizar. Compartir Wi-Fi permite descargar el ZIP. El acceso a reuniones requiere su propio permiso e Internet.
- Cancela el borrado de una copia de prueba, comprueba que sigue disponible y elimina únicamente esa copia con `delete`. Actualiza el segundo equipo y verifica que el audio original siga intacto. Cierra sesión y comprueba que no quedan resultados anteriores.

Informa versión de Windows, paso, resultado esperado, resultado observado y duración. Omite correos, códigos, enlaces privados, audio y transcripciones. Para dejar de usar el piloto, cierra la app y retira la carpeta extraída. La biblioteca local se conserva.

## Transcripción automática con ElevenLabs

Para probar sin consumir créditos, usa Check-Windows.cmd y el reconocimiento local. El respaldo de Speechmatics en Estados Unidos está preparado en esta versión y desactivado en el servidor. Si antes autorizaste Europa, esa autorización no habilita envíos a Estados Unidos.

El piloto usa la cuenta Imba de cada participante. El administrador debe habilitar tu correo en el servidor. No necesitas invitación a un proyecto ni claves de proveedores. En Cuenta, abre Google y escribe en Imba el código de ocho dígitos que te muestre el navegador. Si aparece contenido ajeno, detén la prueba y avisa sin copiarlo. Si aparece deshabilitada, usa la prueba sin conexión de Check-Windows.cmd y el reconocimiento local. No compartas claves ni sesiones.

Para una cuenta habilitada, abre **Account**, actualiza la biblioteca y activa **Automatically transcribe new recordings with ElevenLabs**. Se aplica a las siguientes grabaciones. Al terminar con Stop, Imba envía el audio grabado por internet, incluido el sonido del equipo si está seleccionado. El servidor intenta primero ElevenLabs. Si rechaza la solicitud por credenciales, saldo o saturación, puede enviarla a Speechmatics en Estados Unidos. Cada tramo de hasta 12 minutos usa una solicitud de tu cuota. El límite mensual de Imba sigue vigente con ambos proveedores. Mantén la aplicación abierta. El texto se guarda en la biblioteca local y copiarlo a la cuenta requiere otra confirmación.

No configures claves en Settings. Solo si tienes autorización y cuota, prueba una grabación corta en español e inglés sin datos privados. Comprueba que no se inicia ningún envío en pausa y que al detener aparece un solo texto. Desactiva la opción y verifica que la siguiente grabación se queda local. Si falla la red, revisa el consumo antes de volver a elegir ElevenLabs y pulsar Transcribe. La operación manual vuelve a enviar la grabación completa y puede gastar cuota de nuevo.
