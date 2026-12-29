using System;
using ParcToolkit.Services;

// Compte local jetable créé par la compilation ; son mot de passe arrive par l'environnement.
var user = args[0];
var good = Environment.GetEnvironmentVariable("PTK_PW")!;
var failed = 0;
void Check(string name, bool ok, object? got = null) { Console.WriteLine($"{(ok ? "OK   " : "ECHEC")} {name}{(ok ? "" : " -> " + got)}"); if (!ok) failed++; }
var pc = Environment.MachineName;
var r = SessionLock.CheckPassword(pc, user, good); Check("bon mot de passe accepté", r.Result == UnlockResult.Ok, r);
r = SessionLock.CheckPassword(pc, user, good + "x"); Check("mauvais mot de passe refusé", r.Result == UnlockResult.Wrong, r);
r = SessionLock.CheckPassword(pc, user, good.ToUpperInvariant() == good ? good.ToLowerInvariant() : good.ToUpperInvariant()); Check("majuscules respectées", r.Result == UnlockResult.Wrong, r);
r = SessionLock.CheckPassword(pc, user, ""); Check("mot de passe vide refusé", r.Result == UnlockResult.Cancelled, r);
r = SessionLock.CheckPassword(pc, "inconnu-" + user, good); Check("autre compte refusé", r.Result == UnlockResult.Wrong, r);
r = SessionLock.CheckPassword(SessionLock.Domain, SessionLock.User, good); Check("le mot de passe d'un autre compte ne déverrouille pas la session", r.Result == UnlockResult.Wrong, r);
var hello = await SessionLock.HelloReadyAsync(); Check("Windows Hello interrogé sans erreur", true); Console.WriteLine($"      info : Windows Hello disponible ici : {hello}");
var idle = SessionLock.Idle(); Check("durée d'inactivité plausible", idle >= TimeSpan.Zero && idle < TimeSpan.FromDays(49), idle);
Check("session lancée avec son propre compte", !SessionLock.RunAsOther());
return failed;
