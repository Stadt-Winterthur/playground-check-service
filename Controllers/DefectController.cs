// <copyright company="Vermessungsamt Winterthur">
//      Author: Edgar Butwilowski
//      Copyright (c) Vermessungsamt Winterthur. All rights reserved.
// </copyright>
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using playground_check_service.Configuration;
using playground_check_service.Helper;
using playground_check_service.Model;
using playground_check_service.Services;

namespace playground_check_service.Controllers
{
    /// <summary>
    /// This is the controller for playdevice defects data. Defects data is available
    /// at the /defect route.
    /// </summary>
    /// <remarks>
    /// This class provides the possibility to store defects data in the database.
    /// </remarks>
    [ApiController]
    [Route("[controller]")]
    public class DefectController : ControllerBase
    {
        private readonly ILogger<DefectController> _logger;
        private readonly PushNotificationService _pushNotificationService;

        public DefectController(ILogger<DefectController> logger,
                    PushNotificationService pushNotificationService)
        {
            _logger = logger;
            _pushNotificationService = pushNotificationService;
        }

        // GET defect/
        [HttpGet]
        [Authorize]
        public Defect Get(int tid)
        {
            DefectDAO defectDAO = new DefectDAO();
            return defectDAO.Read(tid);
        }


        // POST defect/
        [HttpPost]
        [Authorize]
        public ActionResult<ErrorMessage> Post([FromBody] Defect defect, bool dryRun = false)
        {
            ErrorMessage result = new ErrorMessage();
            User userFromDb = LoginController.getAuthorizedUser(this.User, dryRun);
            if (userFromDb == null || userFromDb.fid == 0)
            {
                return Unauthorized("Sie sind entweder nicht als Kontrolleur in der " +
                    "Spielplatzkontrolle-Datenbank erfasst oder Sie haben keine Zugriffsberechtigung.");
            }

            if (defect != null)
            {
                try
                {
                    DefectDAO defectDao = new DefectDAO();
                    defectDao.Update(defect, userFromDb, dryRun);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex.Message);
                    result.errorMessage = "SPK-3";
                }
            }
            else
            {
                result.errorMessage = "SPK-4";
            }
            return Ok(result);
        }

        // PUT defect/?inspectiontid=...
        [HttpPut]
        [Authorize]
        public async Task<ActionResult<Defect>> Put([FromBody] Defect defect, bool dryRun = false)
        {
            User userFromDb = LoginController.getAuthorizedUser(this.User, dryRun);
            if (userFromDb == null || userFromDb.fid == 0)
            {
                return Unauthorized("Sie sind entweder nicht als Kontrolleur in der " +
                    "Spielplatzkontrolle-Datenbank erfasst oder Sie haben keine Zugriffsberechtigung.");
            }

            if (defect != null)
            {
                try
                {
                    DefectDAO defectDao = new DefectDAO();
                    defectDao.Insert(defect, userFromDb, dryRun);
                    if (defect.responsibleUserFid > 0 && defect.tid > 0)
                    {
                        User assignedUser = defectDao.ReadActiveUserByFid(defect.responsibleUserFid);
                        if (assignedUser != null)
                        {
                            await _pushNotificationService.SendDefectAssignedNotificationAsync(defect, assignedUser);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex.Message);
                    defect.errorMessage = "SPK-3";
                }
            }
            else
            {
                Defect errorMessage = new Defect();
                errorMessage.errorMessage = "SPK-4";
            }
            return Ok(defect);
        }


        // POST /defect/8800/infomail-sent
        [HttpPost]
        [Route("{tid}/infomail-sent")]
        [Authorize]
        public ActionResult<Defect> MarkInfoMailSent(int tid, bool dryRun = false)
        {
            User userFromDb = LoginController.getAuthorizedUser(this.User, dryRun);
            if (userFromDb == null || userFromDb.fid == 0)
            {
                return Unauthorized("Sie sind entweder nicht als Kontrolleur in der " +
                    "Spielplatzkontrolle-Datenbank erfasst oder Sie haben keine Zugriffsberechtigung.");
            }

            DefectDAO defectDao = new DefectDAO();
            Defect updatedDefect = defectDao.MarkInfoMailSent(tid, dryRun);
            if (updatedDefect == null)
            {
                return BadRequest("Die Infomail konnte nicht protokolliert werden.");
            }
            return Ok(updatedDefect);
        }

        // POST /defect/8800/accept
        [HttpPost]
        [Route("{tid}/accept")]
        [Authorize]
        public ActionResult<ErrorMessage> AcceptAssignment(int tid, [FromBody] Defect? defect = null, bool dryRun = false)
        {
            return SetAssignmentStatus(tid, true, defect?.assignmentComment ?? "", dryRun);
        }

        // POST /defect/8800/reject
        [HttpPost]
        [Route("{tid}/reject")]
        [Authorize]
        public ActionResult<ErrorMessage> RejectAssignment(int tid, [FromBody] Defect? defect = null, bool dryRun = false)
        {
            return SetAssignmentStatus(tid, false, defect?.assignmentComment ?? "", dryRun);
        }

        private ActionResult<ErrorMessage> SetAssignmentStatus(int tid, bool accepted, string comment, bool dryRun)
        {
            ErrorMessage result = new();
            User userFromDb = LoginController.getAuthorizedUser(this.User, dryRun);
            if (userFromDb == null || userFromDb.fid == 0)
            {
                return Unauthorized("Sie sind entweder nicht als Kontrolleur in der " +
                    "Spielplatzkontrolle-Datenbank erfasst oder Sie haben keine Zugriffsberechtigung.");
            }

            try
            {
                DefectDAO defectDao = new();
                bool changed = defectDao.SetAssignmentStatus(tid, userFromDb, accepted, comment, dryRun);
                if (!changed) result.errorMessage = "SPK-3";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not update defect assignment status.");
                result.errorMessage = "SPK-3";
            }
            return Ok(result);
        }

        // GET Defect/Picture/3736373?thumb=true
        [HttpGet]
        [Route("/Defect/Picture/{tid}")]
        [Authorize]
        public IActionResult GetPicture(int tid, bool thumb = false, bool dryRun = false)
        {
            // dryRun is authenticated and never reads or modifies the database.
            if (dryRun) return Ok();

            try
            {
                User userFromDb = LoginController.getAuthorizedUser(this.User, false);
                if (userFromDb == null || userFromDb.fid <= 0 || !userFromDb.active)
                    return Forbid();

                using var pgConn = new NpgsqlConnection(AppConfig.connectionString);
                pgConn.Open();

                var column = thumb ? "picture_base64_thumb" : "picture_base64";
                using var cmd = pgConn.CreateCommand();
                cmd.CommandText = $@"SELECT {column}
                             FROM ""wgr_sp_insp_mangel_foto""
                             WHERE tid = @tid";
                cmd.Parameters.AddWithValue("tid", tid);

                using var reader = cmd.ExecuteReader();
                if (!reader.Read() || reader.IsDBNull(0) ||
                    !SafePicture.TryRead(reader.GetValue(0), out var pictureData, out var mimeType))
                    return NotFound("Kein gültiges Bild vorhanden.");

                SafePicture.SetResponseHeaders(Response, privatePicture: true);
                return File(pictureData, mimeType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load defect picture.");
                return StatusCode(500, "Fehler beim Laden des Bildes.");
            }
        }

        // PUT Defect/Picture/3736373
        [HttpPut]
        [Route("/Defect/Picture/{defectTid}")]
        [Authorize]
        public IActionResult PutPicture([FromBody] DefectPicture defectPic, int defectTid, bool dryRun = false)
        {
            if (dryRun) return Ok();

            User userFromDb = LoginController.getAuthorizedUser(this.User, false);
            if (userFromDb == null || userFromDb.fid <= 0 || !userFromDb.active)
                return Forbid();

            if (defectTid <= 0 || defectPic == null ||
                !SafePicture.IsValidUpload(defectPic.base64StringPicture) ||
                (!string.IsNullOrEmpty(defectPic.base64StringPictureThumb) &&
                    !SafePicture.IsValidUpload(defectPic.base64StringPictureThumb)))
                return BadRequest("Ungültiges Bild oder Bildformat.");

            using var pgConn = new NpgsqlConnection(AppConfig.connectionString);
            pgConn.Open();

            using var insertDefectPicCommand = pgConn.CreateCommand();
            insertDefectPicCommand.CommandText = @"INSERT INTO ""wgr_sp_insp_mangel_foto"" 
                (tid, tid_maengel, picture_base64, picture_base64_thumb, zeitpunkt)
                SELECT
                    (SELECT COALESCE(MAX(tid), 0) + 1 FROM ""wgr_sp_insp_mangel_foto""),
                    @tid_maengel, @picture_base64, @picture_base64_thumb, @zeitpunkt
                WHERE EXISTS (SELECT 1 FROM ""wgr_sp_insp_mangel"" WHERE tid = @tid_maengel)
                RETURNING tid;";

            insertDefectPicCommand.Parameters.AddWithValue("tid_maengel", defectTid);
            insertDefectPicCommand.Parameters.AddWithValue("picture_base64", defectPic.base64StringPicture);
            insertDefectPicCommand.Parameters.AddWithValue("picture_base64_thumb", defectPic.base64StringPictureThumb ?? string.Empty);
            insertDefectPicCommand.Parameters.AddWithValue("zeitpunkt", defectPic.afterFixing);
            var newTid = insertDefectPicCommand.ExecuteScalar();

            if (newTid == null)
                return NotFound("Mangel nicht vorhanden.");

            return Ok(new { tid = newTid });
        }

    }
}