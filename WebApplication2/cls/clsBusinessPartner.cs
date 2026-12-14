using DocumentFormat.OpenXml.Wordprocessing;

using System;
using System.Data;
using Microsoft.Data.SqlClient;
using System.Reflection.Emit;

namespace WebApplication2.cls
{
    public class clsBusinessPartner
    {
        public DataTable SelectBusinessPartner(int Id, int Type, string AName, string EName,string EmpCode,string NationalNumber, int Active, int CompanyID,SqlTransaction trn=null)
        {
            try
            {
                SqlParameter[] prm =
                 { new SqlParameter("@Id", SqlDbType.Int) { Value = Id },
                 new SqlParameter("@Type", SqlDbType.Int) { Value = Type },
      new SqlParameter("@AName", SqlDbType.NVarChar,-1) { Value = AName },
       new SqlParameter("@EName", SqlDbType.NVarChar,-1) { Value = EName },
         new SqlParameter("@EmpCode", SqlDbType.NVarChar,-1) { Value = EmpCode },
             new SqlParameter("@NationalNumber", SqlDbType.NVarChar,-1) { Value = NationalNumber },
        new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
        new SqlParameter("@Active", SqlDbType.Int) { Value = Active },
                }; clsSQL clsSQL = new clsSQL();
                DataTable dt = clsSQL.ExecuteQueryStatement(@"select * from tbl_BusinessPartner where (id=@Id or @Id=0 ) and  
                  (Type=@Type or @Type=0) and   (AName=@AName or @AName='' )
and (EName=@EName or @EName='' )   and (CompanyID=@CompanyID or @CompanyID=0 )
  and (EmpCode=@EmpCode or @EmpCode='' )
 and (NationalNumber=@NationalNumber or @NationalNumber='' )

and (active =@Active or @Active=-1)
                     ", clsSQL.CreateDataBaseConnectionString(CompanyID), prm,trn);

                return dt;
            }
            catch (Exception)
            {

                throw;
            }


        }

        public bool DeleteBusinessPartnerByID(int Id,int CompanyID)
        {
            try
            {
                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                 { new SqlParameter("@Id", SqlDbType.Int) { Value = Id },

                };
                int A = clsSQL.ExecuteNonQueryStatement(@"delete from tbl_BusinessPartner where (id=@Id  )", clsSQL.CreateDataBaseConnectionString(CompanyID), prm);

                return true;
            }
            catch (Exception)
            {

                throw;
            }


        }
        public int InsertBusinessPartner(string AName, string EName, string CommercialName, string Address, string Tel, bool Active, double Limit,
            string Email, int Type, int CompanyID, int CreationUserId, string EmpCode, string StreetName, string HouseNumber,
            string NationalNumber, string PassportNumber, int Nationality, string IDNumber,string TaxNumber
            ,string Job,string BankName, string BankAccountNumber, string Note, SqlTransaction trn= null)
        {
            try
            {
                // EmpCode must be unique when provided; empty is allowed
                if (Simulate.String(EmpCode) != "")
                {
                    DataTable dtEmp = SelectBusinessPartner(0, 0, "", "", Simulate.String(EmpCode), "", -1, CompanyID, trn);
                    if (dtEmp != null && dtEmp.Rows.Count > 0)
                    {
                        return -1; // Emp Code already exists
                    }
                }

                SqlParameter[] prm =
                 { new SqlParameter("@AName", SqlDbType.NVarChar,-1) { Value = AName },
                  new SqlParameter("@EName", SqlDbType.NVarChar,-1) { Value = EName },
                    new SqlParameter("@CommercialName", SqlDbType.NVarChar,-1) { Value = CommercialName },
                      new SqlParameter("@Address", SqlDbType.NVarChar,-1) { Value = Address },
                        new SqlParameter("@Tel", SqlDbType.NVarChar,-1) { Value = Tel },
                          new SqlParameter("@Active", SqlDbType.Bit) { Value = Active },
                          new SqlParameter("@Limit", SqlDbType.Decimal) { Value = Limit },
                                 new SqlParameter("@Email", SqlDbType.NVarChar,-1) { Value = Email },
                    new SqlParameter("@Type", SqlDbType.Int) { Value = Type },
                  new SqlParameter("@CompanyID", SqlDbType.Int) { Value = CompanyID },
                   new SqlParameter("@CreationUserId", SqlDbType.Int) { Value = CreationUserId },
                     new SqlParameter("@CreationDate", SqlDbType.DateTime) { Value = DateTime.Now },

                                           new SqlParameter("@EmpCode", SqlDbType.NVarChar,-1) { Value = EmpCode },
 new SqlParameter("@StreetName", SqlDbType.NVarChar,-1) { Value = StreetName },
  new SqlParameter("@HouseNumber", SqlDbType.NVarChar,-1) { Value = HouseNumber },
    new SqlParameter("@NationalNumber", SqlDbType.NVarChar,-1) { Value = NationalNumber },
      new SqlParameter("@PassportNumber", SqlDbType.NVarChar,-1) { Value = PassportNumber },
          new SqlParameter("@Nationality", SqlDbType.Int) { Value = Nationality },
              new SqlParameter("@IDNumber", SqlDbType.NVarChar,-1) { Value = IDNumber },
               new SqlParameter("@TaxNumber", SqlDbType.NVarChar,-1) { Value = TaxNumber },
   new SqlParameter("@Job", SqlDbType.NVarChar,-1) { Value = Job },
         new SqlParameter("@BankName", SqlDbType.NVarChar,-1) { Value = Simulate.String(  BankName )},
      new SqlParameter("@BankAccountNumber", SqlDbType.NVarChar,-1) { Value = Simulate.String( BankAccountNumber) },
      new SqlParameter("@Note", SqlDbType.NVarChar,-1) { Value = Simulate.String(Note) },

                };

                string a = @"insert into tbl_BusinessPartner(AName,EName, CommercialName,  Address, Tel ,Active ,Limit ,Email ,Type,CompanyID,CreationUserId,CreationDate,EmpCode,StreetName,HouseNumber,NationalNumber,PassportNumber,Nationality,IDNumber,TaxNumber,Job,BankName,BankAccountNumber,Note)
                        OUTPUT INSERTED.ID values         (@AName,@EName,@CommercialName,@Address,@Tel,@Active,@Limit,@Email,@Type,@CompanyID,@CreationUserId,@CreationDate,@EmpCode,@StreetName,@HouseNumber,@NationalNumber,@PassportNumber,@Nationality,@IDNumber,@TaxNumber,@Job,@BankName,@BankAccountNumber,@Note)";
                clsSQL clsSQL = new clsSQL();
                if (trn == null) {
                    return Simulate.Integer32(clsSQL.ExecuteScalar(a, prm, clsSQL.CreateDataBaseConnectionString(CompanyID)));

                }
                else { 
                
                return Simulate.Integer32(clsSQL.ExecuteScalar(a, prm, clsSQL.CreateDataBaseConnectionString(CompanyID),trn));
                
                }

            }
            catch (Exception)
            {

                throw;
            }


        }
        public int UpdateBusinessPartner(int ID, string AName, string EName, string CommercialName, string Address, string Tel, bool Active, double Limit,
            string Email, int Type, int ModificationUserId, string EmpCode, string StreetName, string HouseNumber,
            string NationalNumber, string PassportNumber, int Nationality, string IDNumber,
            string TaxNumber,string Job,int CompanyID,string BankName, string BankAccountNumber, string Note, SqlTransaction trn= null)
        {
            try
            {
                // EmpCode must be unique when provided; empty is allowed (exclude current record)
                if (Simulate.String(EmpCode) != "")
                {
                    DataTable dtEmp = SelectBusinessPartner(0, 0, "", "", Simulate.String(EmpCode), "", -1, CompanyID, trn);
                    if (dtEmp != null && dtEmp.Rows.Count > 0)
                    {
                        for (int i = 0; i < dtEmp.Rows.Count; i++)
                        {
                            if (Simulate.Integer32(dtEmp.Rows[i]["ID"]) != ID)
                            {
                                return -1; // Emp Code already exists on another partner
                            }
                        }
                    }
                }

                clsSQL clsSQL = new clsSQL();

                SqlParameter[] prm =
                 {
                     new SqlParameter("@ID", SqlDbType.Int) { Value = ID },
                  new SqlParameter("@AName", SqlDbType.NVarChar,-1) { Value = AName },
                  new SqlParameter("@EName", SqlDbType.NVarChar,-1) { Value = EName },
                    new SqlParameter("@CommercialName", SqlDbType.NVarChar,-1) { Value = CommercialName },
                      new SqlParameter("@Address", SqlDbType.NVarChar,-1) { Value = Address },
                        new SqlParameter("@Tel", SqlDbType.NVarChar,-1) { Value = Tel },
                          new SqlParameter("@Active", SqlDbType.Bit) { Value = Active },
                          new SqlParameter("@Limit", SqlDbType.Decimal) { Value = Limit },
                                 new SqlParameter("@Email", SqlDbType.NVarChar,-1) { Value = Email },
                    new SqlParameter("@Type", SqlDbType.Int) { Value = Type },

                         new SqlParameter("@ModificationUserId", SqlDbType.Int) { Value = ModificationUserId },
                     new SqlParameter("@ModificationDate", SqlDbType.DateTime) { Value = DateTime.Now },

                                           new SqlParameter("@EmpCode", SqlDbType.NVarChar,-1) { Value = EmpCode },
 new SqlParameter("@StreetName", SqlDbType.NVarChar,-1) { Value = StreetName },
  new SqlParameter("@HouseNumber", SqlDbType.NVarChar,-1) { Value = HouseNumber },
    new SqlParameter("@NationalNumber", SqlDbType.NVarChar,-1) { Value = NationalNumber },
      new SqlParameter("@PassportNumber", SqlDbType.NVarChar,-1) { Value = PassportNumber },
          new SqlParameter("@Nationality", SqlDbType.Int) { Value = Nationality },
              new SqlParameter("@IDNumber", SqlDbType.NVarChar,-1) { Value = IDNumber },
                             new SqlParameter("@TaxNumber", SqlDbType.NVarChar,-1) { Value = TaxNumber },
                                new SqlParameter("@Job", SqlDbType.NVarChar,-1) { Value = Job },
                                         new SqlParameter("@BankName", SqlDbType.NVarChar,-1) { Value = Simulate.String(  BankName) },
      new SqlParameter("@BankAccountNumber", SqlDbType.NVarChar,-1) { Value = Simulate.String(  BankAccountNumber) },
      new SqlParameter("@Note", SqlDbType.NVarChar,-1) { Value = Simulate.String(Note) },
                };
                int A = clsSQL.ExecuteNonQueryStatement(@"update tbl_BusinessPartner set 
                       AName=@AName,
                       EName=@EName,
CommercialName =@CommercialName,
Address=@Address,
Tel=@Tel,
Active=@Active,
Limit=@Limit,
Email=@Email,
Type=@Type,

                       ModificationDate=@ModificationDate,
                       ModificationUserId=@ModificationUserId,
EmpCode=@EmpCode,
StreetName=@StreetName,
HouseNumber=@HouseNumber,
NationalNumber=@NationalNumber,
PassportNumber=@PassportNumber,
Nationality=@Nationality,
IDNumber=@IDNumber,
TaxNumber=@TaxNumber,
Job=@Job,
BankName =@BankName,
BankAccountNumber =@BankAccountNumber,
Note =@Note
                   where id =@id", clsSQL.CreateDataBaseConnectionString(CompanyID), prm, trn);
 
                return A;
            }
            catch (Exception)
            {

                throw;
            }


        }
    }
}
