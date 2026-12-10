/*
  CMC_Logiwa - READ-ONLY login for the AI question box (DEV)
  Login: CMC_Logiwa_ai_dev   Database: Local_CMC_Logiwa_DEV

  The Ask tab runs the SELECT statements the AI writes. They run under THIS login, which can read the schema [ai] (the approved views, no personal
  data: see 026) and NOTHING else: no tables, no procedures, no writing, no schema changes. Even a wrong statement cannot read a label or an address.
  Run through Install-LocalDb.ps1 (it asks for the password and never writes it to disk). In SSMS: replace the password below BEFORE running
  and do not commit the edited file (the script refuses to run while the placeholder is still there).
  Password policy is OFF and the password never expires (owner decision 2026-12-09). Safe to re-run (an existing login keeps its password and settings). Run after 001..024.
*/
USE [master];
GO
DECLARE @pwd nvarchar(128) = N'CHANGE_ME_BEFORE_RUNNING';

IF @pwd = N'CHANGE_ME_' + N'BEFORE_RUNNING'
    THROW 50000, 'Edit the password in this script before running it.', 1;

IF SUSER_ID(N'CMC_Logiwa_ai_dev') IS NULL
BEGIN
    DECLARE @sql nvarchar(max) =
        N'CREATE LOGIN [CMC_Logiwa_ai_dev] WITH PASSWORD = N''' + REPLACE(@pwd, N'''', N'''''') +
        N''', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF, DEFAULT_DATABASE = [Local_CMC_Logiwa_DEV];';
    EXEC (@sql);
    PRINT 'Login CMC_Logiwa_ai_dev created.';
END
ELSE
    PRINT 'Login CMC_Logiwa_ai_dev already exists (password not changed).';
GO

USE [Local_CMC_Logiwa_DEV];
GO
IF USER_ID(N'CMC_Logiwa_ai_dev') IS NULL
    CREATE USER [CMC_Logiwa_ai_dev] FOR LOGIN [CMC_Logiwa_ai_dev] WITH DEFAULT_SCHEMA = [dbo];
GO
PRINT 'CMC_Logiwa_ai_dev: database user created, no roles. Rights are given in 026 (SELECT on schema ai only).';
GO
